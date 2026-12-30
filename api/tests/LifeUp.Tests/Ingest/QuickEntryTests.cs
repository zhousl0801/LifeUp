using System.Net;
using System.Text;
using System.Text.Json;
using LifeUp.Application.History;
using LifeUp.Application.Ingest;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;
using LifeUp.Infrastructure.Ingest;
using LifeUp.Tests.Ledgers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LifeUp.Tests.Ingest;

public sealed class QuickEntryTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 29, 2, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly BusinessToday = new(2026, 12, 29);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Sanitizer_RedactsSensitiveValuesAndPreservesMerchantAmount()
    {
        const string raw = """
            星巴克咖啡 消费 ¥38.50
            身份证 110101199001011234
            卡号 6222 0210 0111 2222 333
            手机 +86 138-0013-8000
            邮箱 test.user@example.com
            商户单号: M20261229000123456789
            验证码: 654321
            账户余额: ¥12,345.67
            支付方式: 余额支付
            尾号8899
            """;

        var sanitized = QuickEntrySanitizer.Redact(raw);

        Assert.Contains("星巴克咖啡", sanitized);
        Assert.Contains("38.50", sanitized);
        Assert.Contains("余额支付", sanitized);
        Assert.DoesNotContain("110101199001011234", sanitized);
        Assert.DoesNotContain("6222 0210 0111 2222 333", sanitized);
        Assert.DoesNotContain("138-0013-8000", sanitized);
        Assert.DoesNotContain("test.user@example.com", sanitized);
        Assert.DoesNotContain("M20261229000123456789", sanitized);
        Assert.DoesNotContain("654321", sanitized);
        Assert.DoesNotContain("12,345.67", sanitized);
        Assert.DoesNotContain("8899", sanitized);
        Assert.Contains("[证件号]", sanitized);
        Assert.Contains("[卡号]", sanitized);
        Assert.Contains("[手机号]", sanitized);
        Assert.Contains("[邮箱]", sanitized);
        Assert.Contains("[单号]", sanitized);
        Assert.Contains("[已脱敏]", sanitized);
        Assert.Contains("[余额已脱敏]", sanitized);
    }

    [Theory]
    [InlineData("Apple Pay · 星巴克", "星巴克")]
    [InlineData("截图记账 · 瑞幸咖啡 · 备选", "瑞幸咖啡")]
    [InlineData("快捷记账 · 便利蜂", "便利蜂")]
    [InlineData("Apple Pay · 未识别商户", null)]
    [InlineData("截图记账 · 基金申购", null)]
    [InlineData("麦当劳", null)]
    [InlineData("老婆礼物", null)]
    [InlineData("和张三吃饭花了120元", null)]
    [InlineData("手机13800138000", null)]
    [InlineData("转账 888.88", null)]
    [InlineData("今天买杯咖啡，顺便打车回家", null)]
    public void ExtractMerchantHint_AllowsOnlyStructuredSafeMerchants(string note, string? expected)
    {
        var result = QuickEntrySanitizer.ExtractMerchantHint(note);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("null", null)]
    [InlineData("\"\"", null)]
    [InlineData("\"   \"", null)]
    [InlineData("12", "12")]
    [InlineData("12.5", "12.5")]
    [InlineData("12.50", "12.50")]
    [InlineData("\"12.50\"", "12.50")]
    [InlineData("\"1,250\"", "1250")]
    [InlineData("\"1,250.50\"", "1250.50")]
    [InlineData("\"¥35.60\"", "35.60")]
    [InlineData("\"￥35.6\"", "35.6")]
    [InlineData("\"CNY 35.60\"", "35.60")]
    [InlineData("\"35.60 CNY\"", "35.60")]
    [InlineData("\"35.60元\"", "35.60")]
    [InlineData("\"RMB 1,234.50\"", "1234.50")]
    public void ApplePayAmountConverter_ParsesValidCnyAmounts(string rawJson, string? expected)
    {
        var json = $"{{\"amount\":{rawJson},\"merchant\":\"星巴克\"}}";

        var parsed = JsonSerializer.Deserialize<QuickEntryApplePayRequest>(json, JsonOptions);

        Assert.NotNull(parsed);
        Assert.Equal(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), parsed.Amount);
    }

    [Theory]
    [InlineData("\"12,50\"")]
    [InlineData("\"1,23.45\"")]
    [InlineData("\"1.234,56\"")]
    [InlineData("\"12,3456\"")]
    [InlineData("\"0,500\"")]
    [InlineData("\"12.345\"")]
    [InlineData("\"12.340\"")]
    [InlineData("12.345")]
    [InlineData("12.340")]
    [InlineData("1e2")]
    [InlineData("\"1e2\"")]
    [InlineData("\"$35.60\"")]
    [InlineData("\"USD 35.60\"")]
    [InlineData("\"35.60 USD\"")]
    [InlineData("\"€35.60\"")]
    [InlineData("\"HK$35.60\"")]
    [InlineData("\"¥\"")]
    [InlineData("\"CNY\"")]
    [InlineData("\"¥35.60元\"")]
    [InlineData("\"-35.60\"")]
    [InlineData("\"+35.60\"")]
    public void ApplePayAmountConverter_RejectsAmbiguousCurrencyOrPrecision(string rawJson)
    {
        var json = $"{{\"amount\":{rawJson},\"merchant\":\"星巴克\"}}";

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<QuickEntryApplePayRequest>(json, JsonOptions));
    }

    [Theory]
    [InlineData("基金申购 1000元", true)]
    [InlineData("信用卡还款 5000", true)]
    [InlineData("零钱提现至银行卡", true)]
    [InlineData("交易关闭", true)]
    [InlineData("星巴克咖啡 38.00", false)]
    [InlineData("美团外卖午餐 25.50", false)]
    public void DetectBlockedReason_BlocksOnlyClearNonConsumption(string text, bool shouldBlock)
    {
        var reason = QuickEntrySanitizer.DetectBlockedReason(text);

        Assert.Equal(shouldBlock, reason is not null);
    }

    [Fact]
    public void RateLimiter_EnforcesPerMinuteAndPerDayLimits()
    {
        var time = new MutableTimeProvider(BaseNow);
        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            MaxRequestsPerMinute = 10,
            MaxRequestsPerDay = 12
        });
        var limiter = new QuickEntryRateLimiter(new BusinessDateProvider(time), options);

        for (var i = 0; i < 10; i++)
        {
            Assert.True(limiter.TryAcquire().IsAllowed);
        }

        var minuteBlocked = limiter.TryAcquire();
        Assert.False(minuteBlocked.IsAllowed);
        Assert.True(minuteBlocked.RetryAfterSeconds >= 1);

        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(limiter.TryAcquire().IsAllowed);
        Assert.True(limiter.TryAcquire().IsAllowed);

        var dayBlocked = limiter.TryAcquire();
        Assert.False(dayBlocked.IsAllowed);
        Assert.Contains("上限", dayBlocked.Reason);

        time.Advance(TimeSpan.FromHours(24));
        Assert.True(limiter.TryAcquire().IsAllowed);
    }

    [Fact]
    public void PreviewToken_RequiresIndependentSigningKeyAndRejectsTamperingExpirationAndWrongLedger()
    {
        var missingKeyOptions = new QuickEntryOptions
        {
            IngestToken = "secret-token-a",
            PreviewSigningKey = "   "
        };
        Assert.False(missingKeyOptions.IsPreviewSigningKeyValid);
        Assert.False(missingKeyOptions.IsReady);
        Assert.Throws<InvalidOperationException>(() => new QuickEntryPreviewTokenService(missingKeyOptions));

        var sameKeyOptions = new QuickEntryOptions
        {
            IngestToken = "secret-token-a",
            PreviewSigningKey = " secret-token-a "
        };
        Assert.False(sameKeyOptions.IsPreviewSigningKeyValid);
        Assert.True(sameKeyOptions.IsPreviewSigningKeySameAsIngestToken);
        Assert.False(sameKeyOptions.IsReady);
        Assert.Throws<InvalidOperationException>(() => new QuickEntryPreviewTokenService(sameKeyOptions));

        var options = new QuickEntryOptions
        {
            IngestToken = "secret-token-a",
            PreviewSigningKey = "independent-preview-signing-key-a",
            PreviewTtlMinutes = 15
        };
        var service = new QuickEntryPreviewTokenService(options);
        var ledgerId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var payload = new QuickEntryPreviewPayload(
            ledgerId,
            requestId,
            LedgerEntryKind.Expense,
            35.60m,
            BusinessToday,
            "星巴克",
            "截图记账 · 星巴克",
            "餐饮",
            BaseNow,
            BaseNow.AddMinutes(15),
            "NONCE123");

        var token = service.Issue(payload);

        Assert.True(service.TryValidate(token, ledgerId, BaseNow.AddMinutes(5), out var decoded, out _));
        Assert.NotNull(decoded);
        Assert.Equal(requestId, decoded.RequestId);
        Assert.Equal(35.60m, decoded.Amount);

        var emptyRequestToken = service.Issue(payload with { RequestId = Guid.Empty });
        Assert.False(service.TryValidate(emptyRequestToken, ledgerId, BaseNow.AddMinutes(5), out _, out _));

        Assert.False(service.TryValidate(token, Guid.NewGuid(), BaseNow.AddMinutes(5), out _, out _));
        Assert.False(service.TryValidate(token, ledgerId, BaseNow.AddMinutes(16), out _, out _));

        var tampered = token[..^2] + (token[^2] == 'A' ? "BA" : "AA");
        Assert.False(service.TryValidate(tampered, ledgerId, BaseNow.AddMinutes(5), out _, out _));

        // 仅轮换 IngestToken 时，独立签名密钥不应受影响（证明未从客户端令牌派生）。
        var rotatedIngestTokenService = new QuickEntryPreviewTokenService(new QuickEntryOptions
        {
            IngestToken = "secret-token-b",
            PreviewSigningKey = "independent-preview-signing-key-a"
        });
        Assert.True(rotatedIngestTokenService.TryValidate(token, ledgerId, BaseNow.AddMinutes(5), out _, out _));

        // 轮换独立 PreviewSigningKey 后，旧预览令牌立即失效。
        var rotatedSigningKeyService = new QuickEntryPreviewTokenService(new QuickEntryOptions
        {
            IngestToken = "secret-token-a",
            PreviewSigningKey = "independent-preview-signing-key-b"
        });
        Assert.False(rotatedSigningKeyService.TryValidate(token, ledgerId, BaseNow.AddMinutes(5), out _, out _));
    }

    [Fact]
    public async Task ModelClient_UsesDeepSeekDefaultsDisablesThinkingAndNeverLogsSecrets()
    {
        var logger = new CapturingLogger<OpenAiCompatibleQuickEntryModelClient>();
        string? capturedUri = null;
        string? capturedBody = null;
        string? capturedAuth = null;

        var handler = new StubHttpMessageHandler(async (request, token) =>
        {
            capturedUri = request.RequestUri?.ToString();
            capturedAuth = request.Headers.Authorization?.ToString();
            capturedBody = await request.Content!.ReadAsStringAsync(token);

            const string content = """
                {"choices":[{"message":{"content":"{\"intent\":\"expense\",\"amount\":38.5,\"businessDate\":\"2026-12-29\",\"category\":\"餐饮\",\"merchant\":\"星巴克\",\"confidence\":0.92,\"reason\":\"咖啡\"}"}}]}
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            ModelBaseUrl = "https://api.deepseek.com",
            ModelApiKey = "sk-test-never-log-me",
            ModelName = "deepseek-flash"
        });
        var client = new OpenAiCompatibleQuickEntryModelClient(httpClient, options, logger);

        var candidate = await client.ParseAsync(
            new QuickEntryModelInput(
                QuickEntryMode.OcrPreview,
                "脱敏后文本",
                FixedAmount: null,
                BusinessToday,
                [new QuickEntryCategoryOption(LedgerEntryKind.Expense, "餐饮", "日常消费")],
                [new QuickEntryMerchantHint("星巴克", LedgerEntryKind.Expense, "餐饮", 3)]),
            CancellationToken.None);

        Assert.Equal("https://api.deepseek.com/chat/completions", capturedUri);
        Assert.Equal("Bearer sk-test-never-log-me", capturedAuth);
        Assert.NotNull(capturedBody);
        using var bodyDoc = JsonDocument.Parse(capturedBody);
        Assert.Equal("deepseek-flash", bodyDoc.RootElement.GetProperty("model").GetString());
        Assert.Equal("json_object", bodyDoc.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal("disabled", bodyDoc.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal("expense", candidate.Intent);
        Assert.Equal(38.5m, candidate.Amount);
        Assert.Equal("餐饮", candidate.Category);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("sk-test-never-log-me", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message => message.Contains("脱敏后文本", StringComparison.Ordinal));
    }

    [Fact]
    public void ModelClient_BuildUriAndThinkingToggleSupportCustomProviders()
    {
        var deepSeekUri = OpenAiCompatibleQuickEntryModelClient.BuildChatCompletionsUri("https://api.deepseek.com/v1/");
        var customUri = OpenAiCompatibleQuickEntryModelClient.BuildChatCompletionsUri("https://gateway.example.test/v1");

        Assert.Equal("https://api.deepseek.com/v1/chat/completions", deepSeekUri.ToString());
        Assert.Equal("https://gateway.example.test/v1/chat/completions", customUri.ToString());
        Assert.True(OpenAiCompatibleQuickEntryModelClient.ShouldDisableThinking(new QuickEntryOptions(), deepSeekUri));
        Assert.False(OpenAiCompatibleQuickEntryModelClient.ShouldDisableThinking(new QuickEntryOptions(), customUri));
        Assert.True(OpenAiCompatibleQuickEntryModelClient.ShouldDisableThinking(new QuickEntryOptions { DisableThinking = true }, customUri));
    }

    [Fact]
    public async Task ParseAndCommit_PassesOnlyVerifiedUneditedQuickEntryHints_BindsRequestId_AndDedupesAcrossPreviews()
    {
        var (service, repository, model) = await CreateServiceAsync();
        var ledger = repository.Ledger!;
        var entryService = new LedgerEntryService(repository, new BusinessDateProvider(new FixedTimeProvider(BaseNow)));

        // 通过快捷入口真实写入 2 条瑞幸咖啡记录（生成 quick-entry.create 原始收据）。
        model.NextCandidate = new QuickEntryModelCandidate("expense", 33.33m, BusinessToday.AddDays(-10), "餐饮", "瑞幸咖啡", 0.96m, "咖啡");
        var genuineApplePay = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(33.33m, "瑞幸咖啡", BusinessDate: BusinessToday.AddDays(-10), RequestId: "hint-luckin-1"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Created, genuineApplePay.Outcome);

        model.NextCandidate = new QuickEntryModelCandidate("expense", 29.00m, BusinessToday.AddDays(-8), "餐饮", "瑞幸咖啡", 0.96m, "咖啡");
        var genuineOcrParse = await service.ParseOcrAsync(new QuickEntryParseRequest("瑞幸咖啡 29.00"), CancellationToken.None);
        var genuineOcrCommit = await service.CommitPreviewAsync(
            new QuickEntryCommitRequest(genuineOcrParse.Data!.PreviewToken, genuineOcrParse.Data.RequestId!.Value, "餐饮"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Created, genuineOcrCommit.Outcome);

        // 2 条经快捷入口写入但事后被用户改写备注的记录（改写为 Apple Pay · 老婆礼物）：新旧商户均不得外发。
        model.NextCandidate = new QuickEntryModelCandidate("expense", 41.00m, BusinessToday.AddDays(-9), "餐饮", "星巴克", 0.96m, "咖啡");
        var editedNote1 = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(41.00m, "星巴克", BusinessDate: BusinessToday.AddDays(-9), RequestId: "hint-edited-1"),
            CancellationToken.None);
        model.NextCandidate = new QuickEntryModelCandidate("expense", 42.00m, BusinessToday.AddDays(-7), "餐饮", "星巴克", 0.96m, "咖啡");
        var editedNote2 = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(42.00m, "星巴克", BusinessDate: BusinessToday.AddDays(-7), RequestId: "hint-edited-2"),
            CancellationToken.None);
        var editedEntry1 = repository.Entries.Single(entry => entry.Id == editedNote1.Data!.EntryId);
        var editedEntry2 = repository.Entries.Single(entry => entry.Id == editedNote2.Data!.EntryId);
        editedEntry1.Update(LedgerEntryKind.Expense, "餐饮", 41.00m, BusinessToday.AddDays(-9), BusinessToday, "Apple Pay · 老婆礼物", BaseNow);
        editedEntry2.Update(LedgerEntryKind.Expense, "餐饮", 42.00m, BusinessToday.AddDays(-7), BusinessToday, "Apple Pay · 老婆礼物", BaseNow);

        // 2 条经快捷入口写入但其中 1 条金额被修改：有效未改写只剩 1 条（< 2），不得外发。
        model.NextCandidate = new QuickEntryModelCandidate("expense", 16.00m, BusinessToday.AddDays(-11), "餐饮", "茶百道", 0.96m, "奶茶");
        var editedAmt1 = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(16.00m, "茶百道", BusinessDate: BusinessToday.AddDays(-11), RequestId: "hint-amt-1"),
            CancellationToken.None);
        model.NextCandidate = new QuickEntryModelCandidate("expense", 17.00m, BusinessToday.AddDays(-12), "餐饮", "茶百道", 0.96m, "奶茶");
        await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(17.00m, "茶百道", BusinessDate: BusinessToday.AddDays(-12), RequestId: "hint-amt-2"),
            CancellationToken.None);
        var amtEntry = repository.Entries.Single(entry => entry.Id == editedAmt1.Data!.EntryId);
        amtEntry.Update(LedgerEntryKind.Expense, "餐饮", 99.00m, BusinessToday.AddDays(-11), BusinessToday, "Apple Pay · 茶百道", BaseNow);

        // 2 条自动来源但来自普通 entry.create（模拟同名前缀工资计划），缺少 quick-entry.create 收据，不得外发。
        await entryService.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 50.00m, BusinessToday.AddDays(-6), "Apple Pay · 工资计划", Guid.NewGuid()),
            LedgerEntrySource.Automatic,
            CancellationToken.None);
        await entryService.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 51.00m, BusinessToday.AddDays(-5), "Apple Pay · 工资计划", Guid.NewGuid()),
            LedgerEntrySource.Automatic,
            CancellationToken.None);

        // 2 条完全没有收据的 Automatic 记录，缺证据不得外发。
        await repository.AddEntryAsync(LedgerEntry.Create(
            ledger.Id, LedgerEntryKind.Expense, "餐饮", 31.00m, BusinessToday.AddDays(-4), BusinessToday,
            "Apple Pay · 无收据店", LedgerEntrySource.Automatic, Guid.NewGuid(), BaseNow.AddDays(-4)), CancellationToken.None);
        await repository.AddEntryAsync(LedgerEntry.Create(
            ledger.Id, LedgerEntryKind.Expense, "餐饮", 32.00m, BusinessToday.AddDays(-3), BusinessToday,
            "Apple Pay · 无收据店", LedgerEntrySource.Automatic, Guid.NewGuid(), BaseNow.AddDays(-3)), CancellationToken.None);

        // 单次自动商户不得外发。
        model.NextCandidate = new QuickEntryModelCandidate("expense", 18.00m, BusinessToday.AddDays(-13), "餐饮", "单次小店", 0.96m, "小吃");
        await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(18.00m, "单次小店", BusinessDate: BusinessToday.AddDays(-13), RequestId: "hint-single"),
            CancellationToken.None);

        // 手动记录（即便带前缀或重复出现）不得外发。
        await entryService.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 20.00m, BusinessToday.AddDays(-5), "Apple Pay · 手动商户", Guid.NewGuid()),
            LedgerEntrySource.Manual,
            CancellationToken.None);
        await entryService.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 20.00m, BusinessToday.AddDays(-4), "Apple Pay · 手动商户", Guid.NewGuid()),
            LedgerEntrySource.Manual,
            CancellationToken.None);

        // 私人短备注不得外发。
        await repository.AddEntryAsync(LedgerEntry.Create(
            ledger.Id, LedgerEntryKind.Expense, "餐饮", 99.00m, BusinessToday.AddDays(-3), BusinessToday,
            "老婆礼物", LedgerEntrySource.Automatic, Guid.NewGuid(), BaseNow.AddDays(-3)), CancellationToken.None);
        await repository.AddEntryAsync(LedgerEntry.Create(
            ledger.Id, LedgerEntryKind.Expense, "餐饮", 99.00m, BusinessToday.AddDays(-2), BusinessToday,
            "老婆礼物", LedgerEntrySource.Automatic, Guid.NewGuid(), BaseNow.AddDays(-2)), CancellationToken.None);

        // 超 90 天记录不得外发。
        model.NextCandidate = new QuickEntryModelCandidate("expense", 15m, BusinessToday.AddDays(-120), "交通", "滴滴出行", 0.96m, "打车");
        await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(15m, "滴滴出行", BusinessDate: BusinessToday.AddDays(-120), RequestId: "hint-old-1"),
            CancellationToken.None);
        model.NextCandidate = new QuickEntryModelCandidate("expense", 16m, BusinessToday.AddDays(-119), "交通", "滴滴出行", 0.96m, "打车");
        await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(16m, "滴滴出行", BusinessDate: BusinessToday.AddDays(-119), RequestId: "hint-old-2"),
            CancellationToken.None);

        await repository.SaveChangesAsync(CancellationToken.None);

        // 确认快捷入口写入使用专属 quick-entry.create 操作名。
        Assert.Contains(repository.MutationReceipts, receipt =>
            receipt.RequestId == genuineOcrParse.Data.RequestId.Value
            && receipt.Operation == QuickEntryService.QuickEntryCreateOperation);

        model.NextCandidate = new QuickEntryModelCandidate("expense", 28.00m, BusinessToday, "餐饮", "瑞幸咖啡", 0.96m, "咖啡");

        var batchLookupsBeforeParse = repository.BatchReceiptLookupCount;
        var parseOutcome = await service.ParseOcrAsync(
            new QuickEntryParseRequest("瑞幸咖啡 实付28.00 手机13800138000 余额88888.88"),
            CancellationToken.None);
        Assert.Equal(batchLookupsBeforeParse + 1, repository.BatchReceiptLookupCount);
        var secondParseOutcome = await service.ParseOcrAsync(
            new QuickEntryParseRequest("瑞幸咖啡 实付28.00"),
            CancellationToken.None);
        Assert.Equal(batchLookupsBeforeParse + 2, repository.BatchReceiptLookupCount);

        Assert.Equal(QuickEntryOutcomeKind.Ok, parseOutcome.Outcome);
        var parse = parseOutcome.Data!;
        var secondParse = secondParseOutcome.Data!;
        Assert.Equal(QuickEntryStatusCodes.Ready, parse.Status);
        Assert.NotNull(parse.PreviewToken);
        Assert.NotNull(parse.RequestId);

        var sentInput = model.LastInput!;
        Assert.DoesNotContain("13800138000", sentInput.SanitizedText);
        Assert.DoesNotContain("88888.88", sentInput.SanitizedText);
        Assert.Contains(sentInput.Categories, category => category.Name == "餐饮");
        Assert.Contains(sentInput.Categories, category => category.Name == "交通");
        Assert.DoesNotContain(sentInput.Categories, category => category.Name == "已停用分类");
        Assert.DoesNotContain(sentInput.Categories, category => category.Name == "停用组子类");
        Assert.DoesNotContain(sentInput.Categories, category => category.Name == "日常消费");
        var hint = Assert.Single(sentInput.MerchantHints);
        Assert.Equal("瑞幸咖啡", hint.Merchant);
        Assert.Equal("餐饮", hint.Category);
        Assert.Equal(2, hint.Count);

        // 更换 RequestId 重放同一预览必须被拒绝。
        var swappedIdOutcome = await service.CommitPreviewAsync(
            new QuickEntryCommitRequest(parse.PreviewToken, Guid.NewGuid(), "交通"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Conflict, swappedIdOutcome.Outcome);

        // 篡改预期金额应被拒绝。
        var tamperOutcome = await service.CommitPreviewAsync(
            new QuickEntryCommitRequest(parse.PreviewToken, parse.RequestId.Value, "交通", ExpectedAmount: 1.00m),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Conflict, tamperOutcome.Outcome);

        // 停用分类覆盖应被拒绝。
        var inactiveCategoryOutcome = await service.CommitPreviewAsync(
            new QuickEntryCommitRequest(parse.PreviewToken, parse.RequestId.Value, "已停用分类"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Invalid, inactiveCategoryOutcome.Outcome);

        // 允许修改为同方向启用二级分类并写入 Automatic。
        var commitOutcome = await service.CommitPreviewAsync(
            new QuickEntryCommitRequest(parse.PreviewToken, parse.RequestId.Value, "交通"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Created, commitOutcome.Outcome);
        Assert.Equal("交通", commitOutcome.Data!.Category);
        Assert.Equal(28.00m, commitOutcome.Data.Amount);
        var created = repository.Entries.Single(entry => entry.RequestId == parse.RequestId.Value);
        Assert.Equal(LedgerEntrySource.Automatic, created.Source);

        // 相同 RequestId 幂等回放。
        var replayOutcome = await service.CommitPreviewAsync(
            new QuickEntryCommitRequest(parse.PreviewToken, parse.RequestId.Value, "交通"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Ok, replayOutcome.Outcome);
        Assert.True(replayOutcome.Data!.IsIdempotentReplay);

        // 另一份有效预览在 5 分钟内同日同金额应被防重拦截。
        var dupOutcome = await service.CommitPreviewAsync(
            new QuickEntryCommitRequest(secondParse.PreviewToken, secondParse.RequestId!.Value, "交通"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Ok, dupOutcome.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Duplicate, dupOutcome.Data!.Status);
    }

    [Fact]
    public async Task ParseOcr_RejectsOverLimitAndBlocksIntent()
    {
        var (service, repository, model) = await CreateServiceAsync();

        var overLimit = await service.ParseOcrAsync(
            new QuickEntryParseRequest(new string('A', 4001)),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Invalid, overLimit.Outcome);
        Assert.Null(model.LastInput);

        var keywordBlocked = await service.ParseOcrAsync(
            new QuickEntryParseRequest("易方达基金申购 1000.00"),
            CancellationToken.None);
        Assert.Equal(QuickEntryStatusCodes.Blocked, keywordBlocked.Data!.Status);
        Assert.Null(model.LastInput);

        model.NextCandidate = new QuickEntryModelCandidate("internal_transfer", 500m, BusinessToday, null, "本人银行卡", 0.9m, "卡间互转");
        var modelBlocked = await service.ParseOcrAsync(
            new QuickEntryParseRequest("转入本人储蓄卡 500.00"),
            CancellationToken.None);
        Assert.Equal(QuickEntryStatusCodes.Blocked, modelBlocked.Data!.Status);
        Assert.Empty(repository.Entries);
    }

    [Fact]
    public async Task ApplePay_EnforcesSystemAmount_VerifiesReplaySourceAndMerchant_AndSupportsTransactionId()
    {
        var (service, repository, model) = await CreateServiceAsync();
        var ledger = repository.Ledger!;

        var missingAmount = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(null, "星巴克"),
            CancellationToken.None);
        Assert.Equal(QuickEntryStatusCodes.Skipped, missingAmount.Data!.Status);
        Assert.Null(model.LastInput);

        var missingMerchant = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(35m, "  "),
            CancellationToken.None);
        Assert.Equal(QuickEntryStatusCodes.Skipped, missingMerchant.Data!.Status);
        Assert.Null(model.LastInput);

        var badGuid = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(35m, "星巴克", RequestId: Guid.Empty.ToString()),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Invalid, badGuid.Outcome);

        var mismatchedIds = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(35m, "星巴克", RequestId: "id-a", TransactionId: "id-b"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Invalid, mismatchedIds.Outcome);

        // 预先写入一笔手动记录（金额/日期/备注文本都与 Apple Pay 相同），不得被跨来源回放泄露。
        var manualRequestId = Guid.NewGuid();
        var entryService = new LedgerEntryService(repository, new BusinessDateProvider(new FixedTimeProvider(BaseNow)));
        await entryService.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 42.50m, BusinessToday, "Apple Pay · 星巴克", manualRequestId),
            LedgerEntrySource.Manual,
            CancellationToken.None);

        var crossSourceAttempt = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(42.50m, "星巴克", RequestId: manualRequestId.ToString()),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Conflict, crossSourceAttempt.Outcome);
        Assert.Equal(0, model.CallCount);

        // 预先写入一笔同前缀 Automatic 工资计划记录（operation = entry.create），同样不得被回放泄露。
        var planLikeRequestId = Guid.NewGuid();
        await entryService.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 43.00m, BusinessToday, "Apple Pay · 星巴克", planLikeRequestId),
            LedgerEntrySource.Automatic,
            CancellationToken.None);

        var crossOperationAttempt = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(43.00m, "星巴克", RequestId: planLikeRequestId.ToString()),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Conflict, crossOperationAttempt.Outcome);
        Assert.Equal(0, model.CallCount);

        // 使用截图来源的 RequestId 也不得被 Apple Pay 回放。
        model.NextCandidate = new QuickEntryModelCandidate("expense", 60.00m, BusinessToday, "餐饮", "肯德基", 0.95m, "餐饮");
        var parseOutcome = await service.ParseOcrAsync(new QuickEntryParseRequest("肯德基 60.00"), CancellationToken.None);
        await service.CommitPreviewAsync(new QuickEntryCommitRequest(parseOutcome.Data!.PreviewToken, parseOutcome.Data.RequestId!.Value, "餐饮"), CancellationToken.None);
        model.CallCount = 0;

        var crossPrefixAttempt = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(60.00m, "肯德基", RequestId: parseOutcome.Data.RequestId.Value.ToString()),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Conflict, crossPrefixAttempt.Outcome);
        Assert.Equal(0, model.CallCount);

        // 模型故意返回错误金额 999.99，服务端必须采用系统金额 51.20，并支持非 GUID transactionId。
        model.NextCandidate = new QuickEntryModelCandidate("expense", 999.99m, BusinessToday, "餐饮", "忽略商户", 0.95m, "咖啡");
        const string txId = "sha256:apple-pay-tx-001";
        var expense = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, "星巴克 尾号1234", BusinessDate: BusinessToday, TransactionId: txId),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Created, expense.Outcome);
        Assert.Equal(51.20m, expense.Data!.Amount);
        Assert.Equal("Apple Pay · 星巴克 尾号[已脱敏]", expense.Data.Note);

        // 模拟用户后续将 DB 备注改成私人内容，回放时仍不得泄露新私人备注，且不调用模型。
        var storedEntry = repository.Entries.Single(entry => entry.Id == expense.Data.EntryId);
        storedEntry.Update(LedgerEntryKind.Expense, "餐饮", 51.20m, BusinessToday, BusinessToday, "私人备注不要外发", BaseNow.AddSeconds(10));
        await repository.SaveChangesAsync(CancellationToken.None);

        model.CallCount = 0;
        var replay = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, "星巴克 尾号1234", RequestId: txId),
            CancellationToken.None);
        Assert.Equal(QuickEntryStatusCodes.Replayed, replay.Data!.Status);
        Assert.Equal("Apple Pay · 星巴克 尾号[已脱敏]", replay.Data.Note);
        Assert.DoesNotContain("私人备注", replay.Data.Message);
        Assert.Equal(0, model.CallCount);

        // 相同 RequestId 换商户必须拒绝回放。
        var wrongMerchantReplay = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, "瑞幸咖啡", RequestId: txId),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Conflict, wrongMerchantReplay.Outcome);
        Assert.Equal(0, model.CallCount);

        // 5 分钟内同金额退款（income）不应被误判为支出重复。
        model.NextCandidate = new QuickEntryModelCandidate("income", 51.20m, BusinessToday, "退款", "星巴克", 0.95m, "退款");
        var refund = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, "星巴克退款", RequestId: Guid.NewGuid().ToString()),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Created, refund.Outcome);
        Assert.Equal(LedgerEntryKind.Income, refund.Data!.Kind);

        // 模型返回无效分类时，Apple Pay 直记必须跳过而不是猜分类。
        model.NextCandidate = new QuickEntryModelCandidate("expense", 19m, BusinessToday, "不存在分类", "小店", 0.5m, "未知");
        var invalidCategory = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(19m, "某小店", RequestId: Guid.NewGuid().ToString()),
            CancellationToken.None);
        Assert.Equal(QuickEntryStatusCodes.Skipped, invalidCategory.Data!.Status);
        Assert.Equal(5, repository.Entries.Count);
    }

    [Fact]
    public async Task WriteWithDedup_ConcurrentDifferentRequestIds_RetryRechecksDuplicateInsideMutationExecutor()
    {
        var baseRepository = new FakeLedgerRepository();
        var dates = new BusinessDateProvider(new FixedTimeProvider(BaseNow));
        var ledger = Ledger.Create(BusinessToday.AddDays(-180), BusinessToday, BaseNow);
        var cash = CashAccount.Create(ledger.Id, 5000m, BusinessToday.AddDays(-180), BaseNow);
        ledger.SetCashAccount(cash);
        await baseRepository.AddAsync(ledger, cash, CancellationToken.None);

        var group = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, BaseNow, isGroup: true);
        var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, BaseNow, group.Id);
        await baseRepository.AddCategoriesAsync([group, dining], CancellationToken.None);
        await baseRepository.SaveChangesAsync(CancellationToken.None);

        var store = new ConcurrentLedgerStore(baseRepository);
        var model = new FakeModelClient
        {
            NextCandidate = new QuickEntryModelCandidate("expense", 32.00m, BusinessToday, "餐饮", "瑞幸咖啡", 0.96m, "咖啡")
        };
        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "test-ingest-token",
            PreviewSigningKey = "test-preview-signing-key-independent",
            ModelApiKey = "test-model-key",
            ModelName = "deepseek-flash",
            DuplicateWindowMinutes = 5
        });

        var repo1 = new ScopedConflictRepository(store);
        var repo2 = new ScopedConflictRepository(store);
        var service1 = new QuickEntryService(repo1, new LedgerEntryService(repo1, dates), dates, model, options, NullLogger<QuickEntryService>.Instance);
        var service2 = new QuickEntryService(repo2, new LedgerEntryService(repo2, dates), dates, model, options, NullLogger<QuickEntryService>.Instance);

        var parse1 = (await service1.ParseOcrAsync(new QuickEntryParseRequest("瑞幸咖啡 32.00"), CancellationToken.None)).Data!;
        var parse2 = (await service2.ParseOcrAsync(new QuickEntryParseRequest("瑞幸咖啡 32.00"), CancellationToken.None)).Data!;

        var results = await Task.WhenAll(
            service1.CommitPreviewAsync(new QuickEntryCommitRequest(parse1.PreviewToken, parse1.RequestId!.Value, "餐饮"), CancellationToken.None),
            service2.CommitPreviewAsync(new QuickEntryCommitRequest(parse2.PreviewToken, parse2.RequestId!.Value, "餐饮"), CancellationToken.None));

        Assert.Single(results, result => result.Outcome == QuickEntryOutcomeKind.Created && result.Data?.Status == QuickEntryStatusCodes.Recorded);
        Assert.Single(results, result => result.Outcome == QuickEntryOutcomeKind.Ok && result.Data?.Status == QuickEntryStatusCodes.Duplicate);
        Assert.Single(baseRepository.Entries);
    }

    [Fact]
    public async Task ApplePay_ConcurrentSameRequestWithModelCategoryDrift_ReplaysWinningReceiptWithout409()
    {
        var baseRepository = new FakeLedgerRepository();
        var dates = new BusinessDateProvider(new FixedTimeProvider(BaseNow));
        var ledger = Ledger.Create(BusinessToday.AddDays(-180), BusinessToday, BaseNow);
        var cash = CashAccount.Create(ledger.Id, 5000m, BusinessToday.AddDays(-180), BaseNow);
        ledger.SetCashAccount(cash);
        await baseRepository.AddAsync(ledger, cash, CancellationToken.None);

        var group = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, BaseNow, isGroup: true);
        var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, BaseNow, group.Id);
        var traffic = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "交通", 1, null, BaseNow, group.Id);
        await baseRepository.AddCategoriesAsync([group, dining, traffic], CancellationToken.None);
        await baseRepository.SaveChangesAsync(CancellationToken.None);

        var store = new ConcurrentLedgerStore(baseRepository);
        var bothEnteredModel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var modelEntered = 0;

        async Task SynchronizeModelAsync(CancellationToken token)
        {
            if (Interlocked.Increment(ref modelEntered) == 2)
            {
                bothEnteredModel.TrySetResult();
            }

            await bothEnteredModel.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "test-ingest-token",
            PreviewSigningKey = "test-preview-signing-key-independent",
            ModelApiKey = "test-model-key",
            ModelName = "deepseek-flash",
            DuplicateWindowMinutes = 5
        });

        var repo1 = new ScopedConflictRepository(store);
        var repo2 = new ScopedConflictRepository(store);
        var model1 = new CallbackModelClient(async (_, token) =>
        {
            await SynchronizeModelAsync(token);
            return new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "星巴克", 0.95m, "咖啡");
        });
        var model2 = new CallbackModelClient(async (_, token) =>
        {
            await SynchronizeModelAsync(token);
            return new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "交通", "星巴克", 0.91m, "漂移");
        });

        var service1 = new QuickEntryService(repo1, new LedgerEntryService(repo1, dates), dates, model1, options, NullLogger<QuickEntryService>.Instance);
        var service2 = new QuickEntryService(repo2, new LedgerEntryService(repo2, dates), dates, model2, options, NullLogger<QuickEntryService>.Instance);

        var results = await Task.WhenAll(
            service1.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, "星巴克", BusinessDate: BusinessToday, RequestId: "ap-drift-1"), CancellationToken.None),
            service2.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, "星巴克", BusinessDate: BusinessToday, RequestId: "ap-drift-1"), CancellationToken.None));

        var created = Assert.Single(results, result => result.Outcome == QuickEntryOutcomeKind.Created && result.Data?.Status == QuickEntryStatusCodes.Recorded);
        var replayed = Assert.Single(results, result => result.Outcome == QuickEntryOutcomeKind.Ok && result.Data?.Status == QuickEntryStatusCodes.Replayed);
        Assert.True(replayed.Data!.IsIdempotentReplay);
        Assert.Equal(created.Data!.EntryId, replayed.Data.EntryId);
        Assert.Equal(created.Data.Category, replayed.Data.Category);
        Assert.Equal(created.Data.Amount, replayed.Data.Amount);
        Assert.Equal("Apple Pay · 星巴克", replayed.Data.Note);
        Assert.Single(baseRepository.Entries);
    }

    [Fact]
    public async Task ApplePay_ConcurrentSameRequestIdWithDifferentMerchantOrCrossEntry_RemainsConflict()
    {
        var baseRepository = new FakeLedgerRepository();
        var dates = new BusinessDateProvider(new FixedTimeProvider(BaseNow));
        var ledger = Ledger.Create(BusinessToday.AddDays(-180), BusinessToday, BaseNow);
        var cash = CashAccount.Create(ledger.Id, 5000m, BusinessToday.AddDays(-180), BaseNow);
        ledger.SetCashAccount(cash);
        await baseRepository.AddAsync(ledger, cash, CancellationToken.None);

        var group = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, BaseNow, isGroup: true);
        var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, BaseNow, group.Id);
        await baseRepository.AddCategoriesAsync([group, dining], CancellationToken.None);
        await baseRepository.SaveChangesAsync(CancellationToken.None);

        var store = new ConcurrentLedgerStore(baseRepository);
        var bothEnteredModel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var modelEntered = 0;

        async Task SynchronizeModelAsync(CancellationToken token)
        {
            if (Interlocked.Increment(ref modelEntered) == 2)
            {
                bothEnteredModel.TrySetResult();
            }

            await bothEnteredModel.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "test-ingest-token",
            PreviewSigningKey = "test-preview-signing-key-independent",
            ModelApiKey = "test-model-key",
            ModelName = "deepseek-flash",
            DuplicateWindowMinutes = 5
        });

        var repo1 = new ScopedConflictRepository(store);
        var repo2 = new ScopedConflictRepository(store);
        var model1 = new CallbackModelClient(async (_, token) =>
        {
            await SynchronizeModelAsync(token);
            return new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "星巴克", 0.95m, "咖啡");
        });
        var model2 = new CallbackModelClient(async (_, token) =>
        {
            await SynchronizeModelAsync(token);
            return new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "瑞幸咖啡", 0.95m, "咖啡");
        });

        var service1 = new QuickEntryService(repo1, new LedgerEntryService(repo1, dates), dates, model1, options, NullLogger<QuickEntryService>.Instance);
        var service2 = new QuickEntryService(repo2, new LedgerEntryService(repo2, dates), dates, model2, options, NullLogger<QuickEntryService>.Instance);

        var results = await Task.WhenAll(
            service1.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, "星巴克", BusinessDate: BusinessToday, RequestId: "ap-diff-merchant"), CancellationToken.None),
            service2.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, "瑞幸咖啡", BusinessDate: BusinessToday, RequestId: "ap-diff-merchant"), CancellationToken.None));

        Assert.Single(results, result => result.Outcome == QuickEntryOutcomeKind.Created);
        Assert.Single(results, result => result.Outcome == QuickEntryOutcomeKind.Conflict);
        Assert.Single(baseRepository.Entries);
    }

    [Fact]
    public async Task ApplePay_PrecheckReceiptMissThenConcurrentCommitBeforeLegacyCheck_ReplaysVerifiedReceiptWithoutModelCall()
    {
        var (baseRepository, hookedRepository, service, model, dates) = await CreateHookedServiceAsync();
        var writerService = CreateQuickEntryService(baseRepository, model, dates);
        var injected = false;

        hookedRepository.BeforeHasLegacyRequestAsync = async (_, _, token) =>
        {
            if (injected)
            {
                return;
            }

            injected = true;
            model.NextCandidate = new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "星巴克", 0.95m, "咖啡");
            var committed = await writerService.RecordApplePayAsync(
                new QuickEntryApplePayRequest(51.20m, "星巴克", BusinessDate: BusinessToday, RequestId: "ap-legacy-race-ok"),
                token);
            Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
            model.CallCount = 0;
        };

        var result = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, "星巴克", BusinessDate: BusinessToday, RequestId: "ap-legacy-race-ok"),
            CancellationToken.None);

        Assert.True(injected);
        Assert.Equal(QuickEntryOutcomeKind.Ok, result.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Replayed, result.Data!.Status);
        Assert.True(result.Data.IsIdempotentReplay);
        Assert.Equal("餐饮", result.Data.Category);
        Assert.Equal(51.20m, result.Data.Amount);
        Assert.Equal("Apple Pay · 星巴克", result.Data.Note);
        Assert.Equal(0, model.CallCount);
        Assert.Single(baseRepository.Entries);
    }

    [Theory]
    [InlineData("different-merchant")]
    [InlineData("cross-entry")]
    [InlineData("no-receipt")]
    public async Task ApplePay_PrecheckReceiptMissThenConcurrentMismatchBeforeLegacyCheck_RemainsConflict(string scenario)
    {
        var (baseRepository, hookedRepository, service, model, dates) = await CreateHookedServiceAsync();
        var ledger = baseRepository.Ledger!;
        var writerService = CreateQuickEntryService(baseRepository, model, dates);
        var entryService = new LedgerEntryService(baseRepository, dates);
        var resolvedRequestId = Guid.NewGuid();
        var rawRequestId = resolvedRequestId.ToString();
        var injected = false;

        hookedRepository.BeforeHasLegacyRequestAsync = async (_, _, token) =>
        {
            if (injected)
            {
                return;
            }

            injected = true;

            if (scenario == "different-merchant")
            {
                model.NextCandidate = new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "瑞幸咖啡", 0.95m, "咖啡");
                var committed = await writerService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(51.20m, "瑞幸咖啡", BusinessDate: BusinessToday, RequestId: rawRequestId),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
            }
            else if (scenario == "cross-entry")
            {
                var created = await entryService.CreateAsync(
                    new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 51.20m, BusinessToday, "Apple Pay · 星巴克", resolvedRequestId),
                    LedgerEntrySource.Automatic,
                    token);
                Assert.Equal(EntryOperationStatus.Created, created.Status);
            }
            else
            {
                await baseRepository.AddEntryAsync(
                    LedgerEntry.Create(
                        ledger.Id,
                        LedgerEntryKind.Expense,
                        "餐饮",
                        51.20m,
                        BusinessToday,
                        BusinessToday,
                        "Apple Pay · 星巴克",
                        LedgerEntrySource.Automatic,
                        resolvedRequestId,
                        BaseNow),
                    token);
                await baseRepository.SaveChangesAsync(token);
            }

            model.CallCount = 0;
        };

        var result = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, "星巴克", BusinessDate: BusinessToday, RequestId: rawRequestId),
            CancellationToken.None);

        Assert.True(injected);
        Assert.Equal(QuickEntryOutcomeKind.Conflict, result.Outcome);
        Assert.Equal(0, model.CallCount);
        Assert.Single(baseRepository.Entries);
    }

    [Theory]
    [InlineData("same-request-same-category")]
    [InlineData("same-request-different-category")]
    [InlineData("same-request-legacy-race-with-receipt")]
    [InlineData("same-request-no-receipt")]
    [InlineData("different-request-duplicate")]
    public async Task CommitPreview_DuplicateWindowAfterPrecheck_ChecksSameRequestReceiptDeterministically(string scenario)
    {
        var (baseRepository, hookedRepository, service, model, dates) = await CreateHookedServiceAsync();
        var ledger = baseRepository.Ledger!;
        var writerService = CreateQuickEntryService(baseRepository, model, dates);

        model.NextCandidate = new QuickEntryModelCandidate("expense", 35.00m, BusinessToday, "餐饮", "星巴克", 0.96m, "咖啡");
        var parse = (await service.ParseOcrAsync(new QuickEntryParseRequest("星巴克 35.00"), CancellationToken.None)).Data!;
        var injected = false;
        var legacyRaceInjected = false;
        var currentFindReceiptCount = 0;
        var findReceiptCountAtInjection = 0;
        var legacyRaceFindReceiptCount = 0;

        hookedRepository.BeforeFindMutationReceiptAsync = (_, _, count) =>
        {
            currentFindReceiptCount = count;
            return Task.CompletedTask;
        };

        if (scenario == "same-request-legacy-race-with-receipt")
        {
            // 在预览令牌 15 分钟有效期内、但超出 5 分钟防重窗口后，让另一请求走真实流程写入同 ID 收据。
            var laterDates = new BusinessDateProvider(new FixedTimeProvider(BaseNow.AddMinutes(6)));
            var laterWriterService = CreateQuickEntryService(baseRepository, model, laterDates);
            hookedRepository.BeforeHasLegacyRequestAsync = async (_, _, token) =>
            {
                if (legacyRaceInjected || currentFindReceiptCount < 2)
                {
                    return;
                }

                legacyRaceInjected = true;
                legacyRaceFindReceiptCount = currentFindReceiptCount;
                var committed = await laterWriterService.CommitPreviewAsync(
                    new QuickEntryCommitRequest(parse.PreviewToken, parse.RequestId!.Value, "餐饮"),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
            };
        }

        hookedRepository.BeforeGetEntriesAsync = async (_, from, to, token) =>
        {
            if (injected || from != BusinessToday || to != BusinessToday)
            {
                return;
            }

            injected = true;
            findReceiptCountAtInjection = currentFindReceiptCount;

            if (scenario == "same-request-same-category")
            {
                var committed = await writerService.CommitPreviewAsync(
                    new QuickEntryCommitRequest(parse.PreviewToken, parse.RequestId!.Value, "餐饮"),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
            }
            else if (scenario == "same-request-different-category")
            {
                var committed = await writerService.CommitPreviewAsync(
                    new QuickEntryCommitRequest(parse.PreviewToken, parse.RequestId!.Value, "交通"),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
            }
            else if (scenario == "same-request-legacy-race-with-receipt")
            {
                // 先写入一条同日同金额记录触发防重命中，随后在 ResolveDuplicateOrSameRequestAsync 的
                // FindMutationReceiptAsync 未命中后、HasLegacyRequestAsync 前再提交同 RequestId 的记录及收据。
                var other = await writerService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(35.00m, "其他商户", BusinessDate: BusinessToday, RequestId: "ocr-dup-other"),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, other.Outcome);
            }
            else if (scenario == "same-request-no-receipt")
            {
                await baseRepository.AddEntryAsync(
                    LedgerEntry.Create(
                        ledger.Id,
                        LedgerEntryKind.Expense,
                        "餐饮",
                        35.00m,
                        BusinessToday,
                        BusinessToday,
                        "截图记账 · 星巴克",
                        LedgerEntrySource.Automatic,
                        parse.RequestId!.Value,
                        BaseNow),
                    token);
                await baseRepository.SaveChangesAsync(token);
            }
            else
            {
                var other = await writerService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(35.00m, "瑞幸咖啡", BusinessDate: BusinessToday, RequestId: "different-ocr-dup"),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, other.Outcome);
            }
        };

        var result = await service.CommitPreviewAsync(
            new QuickEntryCommitRequest(parse.PreviewToken, parse.RequestId!.Value, "餐饮"),
            CancellationToken.None);

        Assert.True(injected);
        Assert.Equal(1, findReceiptCountAtInjection);

        if (scenario is "same-request-same-category" or "same-request-legacy-race-with-receipt")
        {
            Assert.Equal(QuickEntryOutcomeKind.Ok, result.Outcome);
            Assert.Equal(QuickEntryStatusCodes.Replayed, result.Data!.Status);
            Assert.True(result.Data.IsIdempotentReplay);
            Assert.Equal("餐饮", result.Data.Category);

            if (scenario == "same-request-legacy-race-with-receipt")
            {
                Assert.True(legacyRaceInjected);
                Assert.Equal(2, legacyRaceFindReceiptCount);
            }
        }
        else if (scenario is "same-request-different-category" or "same-request-no-receipt")
        {
            Assert.Equal(QuickEntryOutcomeKind.Conflict, result.Outcome);
        }
        else
        {
            Assert.Equal(QuickEntryOutcomeKind.Ok, result.Outcome);
            Assert.Equal(QuickEntryStatusCodes.Duplicate, result.Data!.Status);
        }
    }

    [Theory]
    [InlineData("same-request-same-category")]
    [InlineData("same-request-category-drift")]
    [InlineData("same-request-different-merchant")]
    [InlineData("same-request-cross-entry")]
    [InlineData("different-request-duplicate")]
    public async Task ApplePay_DuplicateWindowAfterPrecheck_ReplaysDriftAndConflictsMismatchInsteadOfDuplicate(string scenario)
    {
        var (baseRepository, hookedRepository, service, model, dates) = await CreateHookedServiceAsync();
        var entryService = new LedgerEntryService(baseRepository, dates);
        var resolvedRequestId = Guid.NewGuid();
        var rawRequestId = resolvedRequestId.ToString();
        var injected = false;
        var currentFindReceiptCount = 0;
        var findReceiptCountAtInjection = 0;
        var modelCallsAtInjection = 0;
        var observedRanges = new List<(DateOnly From, DateOnly To)>();
        var winnerModel = new FakeModelClient();
        var winnerService = CreateQuickEntryService(baseRepository, winnerModel, dates);

        model.NextCandidate = new QuickEntryModelCandidate("expense", 42.00m, BusinessToday, "餐饮", "星巴克", 0.95m, "咖啡");

        hookedRepository.BeforeFindMutationReceiptAsync = (_, _, count) =>
        {
            currentFindReceiptCount = count;
            return Task.CompletedTask;
        };

        hookedRepository.BeforeGetEntriesAsync = async (_, from, to, token) =>
        {
            observedRanges.Add((from, to));

            if (injected || from != BusinessToday || to != BusinessToday)
            {
                return;
            }

            injected = true;
            findReceiptCountAtInjection = currentFindReceiptCount;
            modelCallsAtInjection = model.CallCount;

            if (scenario == "same-request-same-category")
            {
                winnerModel.NextCandidate = new QuickEntryModelCandidate("expense", 42.00m, BusinessToday, "餐饮", "星巴克", 0.95m, "咖啡");
                var committed = await winnerService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(42.00m, "星巴克", BusinessDate: BusinessToday, RequestId: rawRequestId),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
            }
            else if (scenario == "same-request-category-drift")
            {
                winnerModel.NextCandidate = new QuickEntryModelCandidate("expense", 42.00m, BusinessToday, "交通", "星巴克", 0.92m, "漂移");
                var committed = await winnerService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(42.00m, "星巴克", BusinessDate: BusinessToday, RequestId: rawRequestId),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
            }
            else if (scenario == "same-request-different-merchant")
            {
                winnerModel.NextCandidate = new QuickEntryModelCandidate("expense", 42.00m, BusinessToday, "餐饮", "瑞幸咖啡", 0.95m, "咖啡");
                var committed = await winnerService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(42.00m, "瑞幸咖啡", BusinessDate: BusinessToday, RequestId: rawRequestId),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
            }
            else if (scenario == "same-request-cross-entry")
            {
                var created = await entryService.CreateAsync(
                    new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 42.00m, BusinessToday, "Apple Pay · 星巴克", resolvedRequestId),
                    LedgerEntrySource.Automatic,
                    token);
                Assert.Equal(EntryOperationStatus.Created, created.Status);
            }
            else
            {
                winnerModel.NextCandidate = new QuickEntryModelCandidate("expense", 42.00m, BusinessToday, "餐饮", "瑞幸咖啡", 0.95m, "咖啡");
                var other = await winnerService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(42.00m, "瑞幸咖啡", BusinessDate: BusinessToday, RequestId: "ap-dup-other-id"),
                    token);
                Assert.Equal(QuickEntryOutcomeKind.Created, other.Outcome);
            }
        };

        var result = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(42.00m, "星巴克", BusinessDate: BusinessToday, RequestId: rawRequestId),
            CancellationToken.None);

        Assert.Contains(observedRanges, range => range.From == BusinessToday.AddDays(-89) && range.To == BusinessToday);
        Assert.Contains(observedRanges, range => range.From == BusinessToday && range.To == BusinessToday);
        Assert.True(injected);
        Assert.Equal(2, findReceiptCountAtInjection);
        Assert.Equal(1, modelCallsAtInjection);
        Assert.Equal(1, model.CallCount);

        if (scenario is "same-request-same-category" or "same-request-category-drift")
        {
            var expectedCategory = scenario == "same-request-category-drift" ? "交通" : "餐饮";
            Assert.Equal(QuickEntryOutcomeKind.Ok, result.Outcome);
            Assert.Equal(QuickEntryStatusCodes.Replayed, result.Data!.Status);
            Assert.True(result.Data.IsIdempotentReplay);
            Assert.Equal(expectedCategory, result.Data.Category);
            Assert.Equal("Apple Pay · 星巴克", result.Data.Note);
        }
        else if (scenario is "same-request-different-merchant" or "same-request-cross-entry")
        {
            Assert.Equal(QuickEntryOutcomeKind.Conflict, result.Outcome);
        }
        else
        {
            Assert.Equal(QuickEntryOutcomeKind.Ok, result.Outcome);
            Assert.Equal(QuickEntryStatusCodes.Duplicate, result.Data!.Status);
        }

        Assert.Single(baseRepository.Entries);
    }

    [Theory]
    [InlineData("long-42")]
    [InlineData("over-200")]
    [InlineData("redaction-card-tail")]
    [InlineData("redaction-phone")]
    [InlineData("redaction-order-id")]
    [InlineData("redaction-email")]
    [InlineData("internal-whitespace")]
    [InlineData("control-char")]
    public async Task ApplePay_SameIdDateAmount_LongOver200AndRedactionCollisionsConflict_WhileTrimmedRetryReplays(string scenario)
    {
        var (service, repository, model) = await CreateServiceAsync();
        var (firstMerchant, secondMerchant, sensitiveFragment) = scenario switch
        {
            "long-42" => (
                string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "甲店",
                string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "乙店",
                "甲店"),
            "over-200" => (
                string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "甲店",
                string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "乙店",
                "甲店"),
            "redaction-card-tail" => ("星巴克 尾号1234", "星巴克 尾号5678", "1234"),
            "redaction-phone" => ("星巴克 13800138000", "星巴克 13900139000", "13800138000"),
            "redaction-order-id" => ("星巴克 订单号: M202612290001", "星巴克 订单号: M202612290002", "M202612290001"),
            "redaction-email" => ("星巴克 buyer.one@example.com", "星巴克 buyer.two@example.com", "buyer.one@example.com"),
            "internal-whitespace" => ("星巴克  甲店", "星巴克 甲店", "星巴克  甲店"),
            "control-char" => ("星巴克\u0007甲店", "星巴克甲店", "\u0007"),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        var requestId = $"ap-collision-{scenario}";
        model.NextCandidate = new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略模型商户", 0.95m, "咖啡");

        var created = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, firstMerchant, BusinessDate: BusinessToday, RequestId: requestId),
            CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Created, created.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Recorded, created.Data!.Status);
        Assert.NotNull(model.LastInput);
        Assert.True(model.LastInput.SanitizedText.Length <= 40);
        Assert.DoesNotContain(sensitiveFragment, model.LastInput.SanitizedText, StringComparison.Ordinal);

        var storedEntry = Assert.Single(repository.Entries);
        var storedReceipt = Assert.Single(repository.MutationReceipts);
        Assert.True((storedEntry.Note ?? string.Empty).Length <= LedgerEntry.MaximumNoteLength);
        Assert.Equal(64, storedReceipt.Fingerprint.Length);
        Assert.DoesNotContain(sensitiveFragment, storedEntry.Note ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveFragment, storedReceipt.ResponseJson, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveFragment, storedReceipt.BeforeJson ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveFragment, storedReceipt.Fingerprint, StringComparison.Ordinal);

        // 相同 ID/日期/金额但原始商户不同（即便截断或脱敏后展示文本完全一致）必须返回 409 且不调用模型。
        model.CallCount = 0;
        var conflict = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, secondMerchant, BusinessDate: BusinessToday, RequestId: requestId),
            CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Conflict, conflict.Outcome);
        Assert.Equal(0, model.CallCount);
        Assert.Single(repository.Entries);

        // 仅去首尾空格不同的真实同请求重试必须回放 200 replayed，且不泄露原始敏感文本。
        model.CallCount = 0;
        var retry = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, $"  {firstMerchant}\t", BusinessDate: BusinessToday, RequestId: requestId),
            CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Ok, retry.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Replayed, retry.Data!.Status);
        Assert.True(retry.Data.IsIdempotentReplay);
        Assert.Equal(created.Data.EntryId, retry.Data.EntryId);
        Assert.Equal(created.Data.Note, retry.Data.Note);
        Assert.DoesNotContain(sensitiveFragment, retry.Data.Note ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(0, model.CallCount);
        Assert.Single(repository.Entries);
    }

    [Fact]
    public async Task ApplePay_RetryAcceptsEquivalentAmountScaleAndTransactionIdAlias_AndRejectsDifferentAmount()
    {
        var (service, repository, model) = await CreateServiceAsync();
        var longMerchant = string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "甲店";
        model.NextCandidate = new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡");

        var created = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, longMerchant, BusinessDate: BusinessToday, RequestId: "ap-scale-alias-1"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Created, created.Outcome);

        model.CallCount = 0;
        var replay = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.2m, $"  {longMerchant}  ", BusinessDate: BusinessToday, TransactionId: "ap-scale-alias-1"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Ok, replay.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Replayed, replay.Data!.Status);
        Assert.Equal(0, model.CallCount);

        model.CallCount = 0;
        var differentAmount = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.21m, longMerchant, BusinessDate: BusinessToday, TransactionId: "ap-scale-alias-1"),
            CancellationToken.None);
        Assert.Equal(QuickEntryOutcomeKind.Conflict, differentAmount.Outcome);
        Assert.Equal(0, model.CallCount);
        Assert.Single(repository.Entries);
    }

    [Theory]
    [InlineData("long-42-conflict")]
    [InlineData("card-tail-conflict")]
    [InlineData("over-200-category-drift-replay")]
    [InlineData("redacted-intent-drift-replay")]
    public async Task ApplePay_ConcurrentSameRequest_UsesRawIdentityFingerprintWithoutCategory(string scenario)
    {
        var baseRepository = new FakeLedgerRepository();
        var dates = new BusinessDateProvider(new FixedTimeProvider(BaseNow));
        var ledger = Ledger.Create(BusinessToday.AddDays(-180), BusinessToday, BaseNow);
        var cash = CashAccount.Create(ledger.Id, 5000m, BusinessToday.AddDays(-180), BaseNow);
        ledger.SetCashAccount(cash);
        await baseRepository.AddAsync(ledger, cash, CancellationToken.None);

        var expenseGroup = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, BaseNow, isGroup: true);
        var incomeGroup = EntryCategory.Create(ledger.Id, LedgerEntryKind.Income, "收入", 0, null, BaseNow, isGroup: true);
        var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, BaseNow, expenseGroup.Id);
        var traffic = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "交通", 1, null, BaseNow, expenseGroup.Id);
        var refund = EntryCategory.Create(ledger.Id, LedgerEntryKind.Income, "退款", 0, null, BaseNow, incomeGroup.Id);
        await baseRepository.AddCategoriesAsync([expenseGroup, incomeGroup, dining, traffic, refund], CancellationToken.None);
        await baseRepository.SaveChangesAsync(CancellationToken.None);

        var (firstMerchant, secondMerchant, firstCandidate, secondCandidate, expectReplay) = scenario switch
        {
            "long-42-conflict" => (
                string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "甲店",
                string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "乙店",
                new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡"),
                new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡"),
                false),
            "card-tail-conflict" => (
                "星巴克 尾号1234",
                "星巴克 尾号5678",
                new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡"),
                new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡"),
                false),
            "over-200-category-drift-replay" => (
                string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "甲店",
                $"  {string.Concat(Enumerable.Repeat("连锁咖啡", 60))}甲店  ",
                new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡"),
                new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "交通", "忽略", 0.91m, "漂移"),
                true),
            "redacted-intent-drift-replay" => (
                "星巴克 尾号1234",
                "  星巴克 尾号1234  ",
                new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡"),
                new QuickEntryModelCandidate("income", 51.20m, BusinessToday, "退款", "忽略", 0.90m, "意图漂移"),
                true),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        var store = new ConcurrentLedgerStore(baseRepository);
        var bothEnteredModel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var modelEntered = 0;

        async Task SynchronizeModelAsync(CancellationToken token)
        {
            if (Interlocked.Increment(ref modelEntered) == 2)
            {
                bothEnteredModel.TrySetResult();
            }

            await bothEnteredModel.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "test-ingest-token",
            PreviewSigningKey = "test-preview-signing-key-independent",
            ModelApiKey = "test-model-key",
            ModelName = "deepseek-flash",
            DuplicateWindowMinutes = 5
        });

        var repo1 = new ScopedConflictRepository(store);
        var repo2 = new ScopedConflictRepository(store);
        var model1 = new CallbackModelClient(async (_, token) =>
        {
            await SynchronizeModelAsync(token);
            return firstCandidate;
        });
        var model2 = new CallbackModelClient(async (_, token) =>
        {
            await SynchronizeModelAsync(token);
            return secondCandidate;
        });
        var service1 = new QuickEntryService(repo1, new LedgerEntryService(repo1, dates), dates, model1, options, NullLogger<QuickEntryService>.Instance);
        var service2 = new QuickEntryService(repo2, new LedgerEntryService(repo2, dates), dates, model2, options, NullLogger<QuickEntryService>.Instance);

        var requestId = $"ap-concurrent-{scenario}";
        var results = await Task.WhenAll(
            service1.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, firstMerchant, BusinessDate: BusinessToday, RequestId: requestId), CancellationToken.None),
            service2.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, secondMerchant, BusinessDate: BusinessToday, RequestId: requestId), CancellationToken.None));

        var created = Assert.Single(results, result => result.Outcome == QuickEntryOutcomeKind.Created && result.Data?.Status == QuickEntryStatusCodes.Recorded);

        if (expectReplay)
        {
            var replayed = Assert.Single(results, result => result.Outcome == QuickEntryOutcomeKind.Ok && result.Data?.Status == QuickEntryStatusCodes.Replayed);
            Assert.True(replayed.Data!.IsIdempotentReplay);
            Assert.Equal(created.Data!.EntryId, replayed.Data.EntryId);
            Assert.Equal(created.Data.Kind, replayed.Data.Kind);
            Assert.Equal(created.Data.Category, replayed.Data.Category);
            Assert.Equal(created.Data.Note, replayed.Data.Note);
        }
        else
        {
            Assert.Single(results, result => result.Outcome == QuickEntryOutcomeKind.Conflict);
        }

        Assert.Single(baseRepository.Entries);
    }

    [Theory]
    [InlineData("long-42-conflict")]
    [InlineData("card-tail-conflict")]
    [InlineData("over-200-drift-replay")]
    public async Task ApplePay_DuplicateWindowWithLongOrRedactedMerchants_UsesRawIdentityFingerprint(string scenario)
    {
        var (baseRepository, hookedRepository, service, model, dates) = await CreateHookedServiceAsync();
        var winnerModel = new FakeModelClient();
        var winnerService = CreateQuickEntryService(baseRepository, winnerModel, dates);
        var requestId = $"ap-dup-raw-{scenario}";
        var injected = false;
        var currentFindReceiptCount = 0;
        var findReceiptCountAtInjection = 0;
        var modelCallsAtInjection = 0;

        var (firstMerchant, winnerMerchant, winnerCategory, expectReplay) = scenario switch
        {
            "long-42-conflict" => (
                string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "甲店",
                string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "乙店",
                "餐饮",
                false),
            "card-tail-conflict" => (
                "星巴克 尾号1234",
                "星巴克 尾号5678",
                "餐饮",
                false),
            "over-200-drift-replay" => (
                string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "甲店",
                $"  {string.Concat(Enumerable.Repeat("连锁咖啡", 60))}甲店  ",
                "交通",
                true),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        model.NextCandidate = new QuickEntryModelCandidate("expense", 46.00m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡");
        winnerModel.NextCandidate = new QuickEntryModelCandidate("expense", 46.00m, BusinessToday, winnerCategory, "忽略", 0.95m, "获胜");

        hookedRepository.BeforeFindMutationReceiptAsync = (_, _, count) =>
        {
            currentFindReceiptCount = count;
            return Task.CompletedTask;
        };

        hookedRepository.BeforeGetEntriesAsync = async (_, from, to, token) =>
        {
            if (injected || from != BusinessToday || to != BusinessToday)
            {
                return;
            }

            injected = true;
            findReceiptCountAtInjection = currentFindReceiptCount;
            modelCallsAtInjection = model.CallCount;
            var committed = await winnerService.RecordApplePayAsync(
                new QuickEntryApplePayRequest(46.00m, winnerMerchant, BusinessDate: BusinessToday, RequestId: requestId),
                token);
            Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
        };

        var result = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(46.00m, firstMerchant, BusinessDate: BusinessToday, RequestId: requestId),
            CancellationToken.None);

        Assert.True(injected);
        Assert.Equal(2, findReceiptCountAtInjection);
        Assert.Equal(1, modelCallsAtInjection);
        Assert.Equal(1, model.CallCount);

        if (expectReplay)
        {
            Assert.Equal(QuickEntryOutcomeKind.Ok, result.Outcome);
            Assert.Equal(QuickEntryStatusCodes.Replayed, result.Data!.Status);
            Assert.True(result.Data.IsIdempotentReplay);
            Assert.Equal("交通", result.Data.Category);
        }
        else
        {
            Assert.Equal(QuickEntryOutcomeKind.Conflict, result.Outcome);
        }

        Assert.Single(baseRepository.Entries);
    }

    [Theory]
    [InlineData("long-42-conflict")]
    [InlineData("card-tail-conflict")]
    [InlineData("over-200-drift-replay")]
    public async Task ApplePay_PostConflictFallback_UsesRawIdentityFingerprint(string scenario)
    {
        var (baseRepository, hookedRepository, service, model, dates) = await CreateHookedServiceAsync();
        var winnerModel = new FakeModelClient();
        var winnerService = CreateQuickEntryService(baseRepository, winnerModel, dates);
        var requestId = $"ap-fallback-{scenario}";
        var injected = false;
        var saveAttempts = 0;

        var (firstMerchant, winnerMerchant, winnerCategory, expectReplay) = scenario switch
        {
            "long-42-conflict" => (
                string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "甲店",
                string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "乙店",
                "餐饮",
                false),
            "card-tail-conflict" => (
                "星巴克 尾号1234",
                "星巴克 尾号5678",
                "餐饮",
                false),
            "over-200-drift-replay" => (
                string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "甲店",
                $"  {string.Concat(Enumerable.Repeat("连锁咖啡", 60))}甲店  ",
                "交通",
                true),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        model.NextCandidate = new QuickEntryModelCandidate("expense", 47.00m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡");
        winnerModel.NextCandidate = new QuickEntryModelCandidate("expense", 47.00m, BusinessToday, winnerCategory, "忽略", 0.95m, "获胜");

        // 模拟 MutationExecutor 三次保存均遇到并发冲突直到耗尽重试上限返回 Conflict，
        // 随后由获胜者提交同 RequestId 记录，强制进入 RecordApplePayAsync 冲突重读回放分支。
        hookedRepository.BeforeSaveChangesAsync = _ =>
        {
            saveAttempts++;
            throw new ConcurrencyConflictException(new InvalidOperationException("simulated exhausted concurrency conflict"));
        };

        hookedRepository.BeforeFindMutationReceiptAsync = async (_, _, count) =>
        {
            if (injected || count < 6)
            {
                return;
            }

            injected = true;
            var committed = await winnerService.RecordApplePayAsync(
                new QuickEntryApplePayRequest(47.00m, winnerMerchant, BusinessDate: BusinessToday, RequestId: requestId),
                CancellationToken.None);
            Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
        };

        var result = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(47.00m, firstMerchant, BusinessDate: BusinessToday, RequestId: requestId),
            CancellationToken.None);

        Assert.Equal(3, saveAttempts);
        Assert.True(injected);

        if (expectReplay)
        {
            Assert.Equal(QuickEntryOutcomeKind.Ok, result.Outcome);
            Assert.Equal(QuickEntryStatusCodes.Replayed, result.Data!.Status);
            Assert.True(result.Data.IsIdempotentReplay);
            Assert.Equal("交通", result.Data.Category);
        }
        else
        {
            Assert.Equal(QuickEntryOutcomeKind.Conflict, result.Outcome);
        }

        Assert.Single(baseRepository.Entries);
    }

    [Fact]
    public async Task ApplePay_PrecheckLegacyRace_RejectsLongMerchantCollisionWithoutModelCall()
    {
        var (baseRepository, hookedRepository, service, model, dates) = await CreateHookedServiceAsync();
        var writerService = CreateQuickEntryService(baseRepository, model, dates);
        var firstMerchant = string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "甲店";
        var secondMerchant = string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "乙店";
        var injected = false;

        hookedRepository.BeforeHasLegacyRequestAsync = async (_, _, token) =>
        {
            if (injected)
            {
                return;
            }

            injected = true;
            model.NextCandidate = new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡");
            var committed = await writerService.RecordApplePayAsync(
                new QuickEntryApplePayRequest(51.20m, firstMerchant, BusinessDate: BusinessToday, RequestId: "ap-legacy-long-collision"),
                token);
            Assert.Equal(QuickEntryOutcomeKind.Created, committed.Outcome);
            model.CallCount = 0;
        };

        var result = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, secondMerchant, BusinessDate: BusinessToday, RequestId: "ap-legacy-long-collision"),
            CancellationToken.None);

        Assert.True(injected);
        Assert.Equal(QuickEntryOutcomeKind.Conflict, result.Outcome);
        Assert.Equal(0, model.CallCount);
        Assert.Single(baseRepository.Entries);
    }

    [Theory]
    [InlineData("after-40")]
    [InlineData("straddle-40")]
    [InlineData("over-200")]
    [InlineData("control-char-after-40")]
    public async Task ApplePay_BlockRule_IsNotBypassedByTruncation(string scenario)
    {
        var (service, repository, model) = await CreateServiceAsync();
        var merchant = scenario switch
        {
            "after-40" => string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "基金申购",
            "straddle-40" => new string('A', 39) + "信用卡还款",
            "over-200" => string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "零钱提现",
            "control-char-after-40" => string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "基金\u0007申购",
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        var result = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(100.00m, merchant, BusinessDate: BusinessToday, RequestId: $"ap-block-{scenario}"),
            CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Ok, result.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Blocked, result.Data!.Status);
        Assert.Equal(0, model.CallCount);
        Assert.Empty(repository.Entries);
    }

    [Theory]
    [InlineData(38, true)]
    [InlineData(39, false)]
    [InlineData(40, false)]
    public void SanitizeMerchant_PreservesLengthCapAndDoesNotSplitSurrogatePair(int prefixLength, bool keepsEmoji)
    {
        var rawMerchant = new string('甲', prefixLength) + "😀店";
        var expected = keepsEmoji ? new string('甲', prefixLength) + "😀" : new string('甲', prefixLength);

        var result = QuickEntrySanitizer.SanitizeMerchant(rawMerchant);

        Assert.Equal(expected, result);
        Assert.True(result.Length <= 40);
        Assert.False(HasUnpairedSurrogate(result));
        Assert.DoesNotContain('\uFFFD', result);
    }

    [Fact]
    public void SanitizeMerchant_TrimsTrailingSpaceAfterBackingOffSurrogatePair()
    {
        var rawMerchant = new string('甲', 38) + " 😀店";

        var result = QuickEntrySanitizer.SanitizeMerchant(rawMerchant);

        Assert.Equal(new string('甲', 38), result);
        Assert.True(result.Length <= 40);
        Assert.False(HasUnpairedSurrogate(result));
    }

    [Theory]
    [InlineData(38, true, "😀分店")]
    [InlineData(39, false, "😀分店")]
    [InlineData(39, false, "🤔店")]
    [InlineData(40, false, "😀分店")]
    public async Task ApplePay_SurrogatePairBoundary_ReplaysSameRequestAndConflictsDifferentSuffix(
        int prefixLength,
        bool keepsEmoji,
        string otherSuffix)
    {
        var (service, repository, model) = await CreateServiceAsync();
        var prefix = new string('甲', prefixLength);
        var firstMerchant = prefix + "😀店";
        var differentSuffixMerchant = prefix + otherSuffix;
        var expectedMerchant = keepsEmoji ? prefix + "😀" : prefix;
        var expectedNote = $"Apple Pay · {expectedMerchant}";
        var requestId = $"ap-surrogate-{prefixLength}-{otherSuffix}";
        model.NextCandidate = new QuickEntryModelCandidate("expense", 51.20m, BusinessToday, "餐饮", "忽略", 0.95m, "咖啡");

        var created = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, firstMerchant, BusinessDate: BusinessToday, RequestId: requestId),
            CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Created, created.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Recorded, created.Data!.Status);
        Assert.Equal(expectedNote, created.Data.Note);
        Assert.Equal(expectedMerchant, model.LastInput!.SanitizedText);
        Assert.True(model.LastInput.SanitizedText.Length <= 40);
        Assert.False(HasUnpairedSurrogate(expectedMerchant));

        var storedEntry = Assert.Single(repository.Entries);
        var storedReceipt = Assert.Single(repository.MutationReceipts);
        Assert.Equal(expectedNote, storedEntry.Note);
        Assert.False(HasUnpairedSurrogate(storedEntry.Note ?? string.Empty));
        Assert.DoesNotContain('\uFFFD', storedReceipt.ResponseJson);
        Assert.DoesNotContain("\\uFFFD", storedReceipt.ResponseJson, StringComparison.OrdinalIgnoreCase);

        model.CallCount = 0;
        var replayed = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, $"  {firstMerchant}  ", BusinessDate: BusinessToday, RequestId: requestId),
            CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Ok, replayed.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Replayed, replayed.Data!.Status);
        Assert.True(replayed.Data.IsIdempotentReplay);
        Assert.Equal(created.Data.EntryId, replayed.Data.EntryId);
        Assert.Equal(expectedNote, replayed.Data.Note);
        Assert.Equal(0, model.CallCount);
        Assert.Single(repository.Entries);

        model.CallCount = 0;
        var conflict = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(51.20m, differentSuffixMerchant, BusinessDate: BusinessToday, RequestId: requestId),
            CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Conflict, conflict.Outcome);
        Assert.Equal(0, model.CallCount);
        Assert.Single(repository.Entries);
    }

    [Theory]
    [InlineData(38, true)]
    [InlineData(39, false)]
    [InlineData(40, false)]
    public async Task ParseAndCommit_OcrSurrogatePairBoundary_SanitizesAndReplaysWithoutSplitting(
        int prefixLength,
        bool keepsEmoji)
    {
        var (service, repository, model) = await CreateServiceAsync();
        var prefix = new string('甲', prefixLength);
        var rawMerchant = prefix + "😀店";
        var expectedMerchant = keepsEmoji ? prefix + "😀" : prefix;
        var expectedNote = $"截图记账 · {expectedMerchant}";
        model.NextCandidate = new QuickEntryModelCandidate("expense", 36.80m, BusinessToday, "餐饮", rawMerchant, 0.95m, "咖啡");

        var parseOutcome = await service.ParseOcrAsync(new QuickEntryParseRequest("咖啡 36.80"), CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Ok, parseOutcome.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Ready, parseOutcome.Data!.Status);
        Assert.Equal(expectedMerchant, parseOutcome.Data.Candidate!.Merchant);
        Assert.Equal(expectedNote, parseOutcome.Data.Candidate.Note);
        Assert.False(HasUnpairedSurrogate(parseOutcome.Data.Candidate.Merchant));
        Assert.False(HasUnpairedSurrogate(parseOutcome.Data.Candidate.Note));

        var commitRequest = new QuickEntryCommitRequest(parseOutcome.Data.PreviewToken, parseOutcome.Data.RequestId!.Value, "餐饮");
        var created = await service.CommitPreviewAsync(commitRequest, CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Created, created.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Recorded, created.Data!.Status);
        Assert.Equal(expectedNote, created.Data.Note);

        var storedEntry = Assert.Single(repository.Entries);
        var storedReceipt = Assert.Single(repository.MutationReceipts);
        Assert.Equal(expectedNote, storedEntry.Note);
        Assert.False(HasUnpairedSurrogate(storedEntry.Note ?? string.Empty));
        Assert.DoesNotContain('\uFFFD', storedReceipt.ResponseJson);
        Assert.DoesNotContain("\\uFFFD", storedReceipt.ResponseJson, StringComparison.OrdinalIgnoreCase);

        var replayed = await service.CommitPreviewAsync(commitRequest, CancellationToken.None);

        Assert.Equal(QuickEntryOutcomeKind.Ok, replayed.Outcome);
        Assert.Equal(QuickEntryStatusCodes.Replayed, replayed.Data!.Status);
        Assert.True(replayed.Data.IsIdempotentReplay);
        Assert.Equal(created.Data.EntryId, replayed.Data.EntryId);
        Assert.Equal(expectedNote, replayed.Data.Note);
        Assert.Single(repository.Entries);
    }

    [Theory]
    [InlineData(78, true)]
    [InlineData(79, false)]
    [InlineData(80, false)]
    public async Task ParseOcr_And_ApplePay_ReasonTruncation_DoesNotSplitSurrogatePair(int prefixLength, bool keepsEmoji)
    {
        var (service, repository, model) = await CreateServiceAsync();
        var prefix = new string('甲', prefixLength);
        var expectedReason = keepsEmoji ? prefix + "😀" : prefix;
        model.NextCandidate = new QuickEntryModelCandidate("internal_transfer", 50.00m, BusinessToday, null, "测试商户", 0.9m, prefix + "😀因");

        var ocrResult = await service.ParseOcrAsync(new QuickEntryParseRequest("转账 50.00"), CancellationToken.None);
        var applePayResult = await service.RecordApplePayAsync(
            new QuickEntryApplePayRequest(50.00m, "测试商户", BusinessDate: BusinessToday, RequestId: $"ap-reason-{prefixLength}"),
            CancellationToken.None);

        Assert.Equal(QuickEntryStatusCodes.Blocked, ocrResult.Data!.Status);
        Assert.Equal($"判定为内部划转：{expectedReason}", ocrResult.Data.Message);
        Assert.False(HasUnpairedSurrogate(ocrResult.Data.Message));
        Assert.DoesNotContain('\uFFFD', ocrResult.Data.Message);

        Assert.Equal(QuickEntryStatusCodes.Blocked, applePayResult.Data!.Status);
        Assert.Equal($"判定为内部划转：{expectedReason}", applePayResult.Data.Message);
        Assert.False(HasUnpairedSurrogate(applePayResult.Data.Message));
        Assert.DoesNotContain('\uFFFD', applePayResult.Data.Message);
        Assert.Empty(repository.Entries);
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

    private static async Task<(
        FakeLedgerRepository BaseRepository,
        HookedLedgerRepository HookedRepository,
        QuickEntryService Service,
        FakeModelClient Model,
        BusinessDateProvider Dates)> CreateHookedServiceAsync()
    {
        var baseRepository = new FakeLedgerRepository();
        var dates = new BusinessDateProvider(new FixedTimeProvider(BaseNow));
        var ledger = Ledger.Create(BusinessToday.AddDays(-180), BusinessToday, BaseNow);
        var cash = CashAccount.Create(ledger.Id, 5000m, BusinessToday.AddDays(-180), BaseNow);
        ledger.SetCashAccount(cash);
        await baseRepository.AddAsync(ledger, cash, CancellationToken.None);

        var group = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, BaseNow, isGroup: true);
        var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, BaseNow, group.Id);
        var traffic = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "交通", 1, null, BaseNow, group.Id);
        await baseRepository.AddCategoriesAsync([group, dining, traffic], CancellationToken.None);
        await baseRepository.SaveChangesAsync(CancellationToken.None);

        var hookedRepository = new HookedLedgerRepository(baseRepository);
        var model = new FakeModelClient();
        var service = CreateQuickEntryService(hookedRepository, model, dates);
        return (baseRepository, hookedRepository, service, model, dates);
    }

    private static QuickEntryService CreateQuickEntryService(
        ILedgerRepository repository,
        IQuickEntryModelClient model,
        BusinessDateProvider dates)
    {
        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "test-ingest-token",
            PreviewSigningKey = "test-preview-signing-key-independent",
            ModelApiKey = "test-model-key",
            ModelName = "deepseek-flash",
            MaxTextLength = 4000,
            PreviewTtlMinutes = 15,
            DuplicateWindowMinutes = 5,
            MerchantHistoryDays = 90
        });

        return new QuickEntryService(
            repository,
            new LedgerEntryService(repository, dates),
            dates,
            model,
            options,
            NullLogger<QuickEntryService>.Instance);
    }

    private static async Task<(QuickEntryService Service, FakeLedgerRepository Repository, FakeModelClient Model)> CreateServiceAsync()
    {
        var repository = new FakeLedgerRepository();
        var dates = new BusinessDateProvider(new FixedTimeProvider(BaseNow));
        var ledger = Ledger.Create(BusinessToday.AddDays(-180), BusinessToday, BaseNow);
        var cash = CashAccount.Create(ledger.Id, 5000m, BusinessToday.AddDays(-180), BaseNow);
        ledger.SetCashAccount(cash);
        await repository.AddAsync(ledger, cash, CancellationToken.None);

        var activeGroup = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, BaseNow, isGroup: true);
        var inactiveGroup = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "停用组", 1, null, BaseNow, isGroup: true);
        inactiveGroup.SetActive(false, BaseNow);
        var incomeGroup = EntryCategory.Create(ledger.Id, LedgerEntryKind.Income, "收入", 0, null, BaseNow, isGroup: true);

        var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, BaseNow, activeGroup.Id);
        var traffic = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "交通", 1, null, BaseNow, activeGroup.Id);
        var disabledLeaf = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "已停用分类", 2, null, BaseNow, activeGroup.Id);
        disabledLeaf.SetActive(false, BaseNow);
        var underInactiveGroup = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "停用组子类", 0, null, BaseNow, inactiveGroup.Id);
        var refund = EntryCategory.Create(ledger.Id, LedgerEntryKind.Income, "退款", 0, null, BaseNow, incomeGroup.Id);

        await repository.AddCategoriesAsync(
            [activeGroup, inactiveGroup, incomeGroup, dining, traffic, disabledLeaf, underInactiveGroup, refund],
            CancellationToken.None);
        await repository.SaveChangesAsync(CancellationToken.None);

        var entryService = new LedgerEntryService(repository, dates);
        var model = new FakeModelClient();
        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "test-ingest-token",
            PreviewSigningKey = "test-preview-signing-key-independent",
            ModelApiKey = "test-model-key",
            ModelName = "deepseek-flash",
            MaxTextLength = 4000,
            PreviewTtlMinutes = 15,
            DuplicateWindowMinutes = 5,
            MerchantHistoryDays = 90
        });

        var service = new QuickEntryService(
            repository,
            entryService,
            dates,
            model,
            options,
            NullLogger<QuickEntryService>.Instance);

        return (service, repository, model);
    }

    private sealed class ConcurrentLedgerStore(FakeLedgerRepository inner)
    {
        private readonly object _sync = new();
        private readonly TaskCompletionSource _bothEnteredSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _enteredSaveCount;
        private bool _winnerCommitted;

        public FakeLedgerRepository Inner => inner;

        public object Sync => _sync;

        public async Task CommitAsync(
            List<LedgerEntry> pendingEntries,
            List<MutationReceipt> pendingReceipts,
            CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _enteredSaveCount) == 2)
            {
                _bothEnteredSave.TrySetResult();
            }

            await _bothEnteredSave.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

            lock (_sync)
            {
                if (_winnerCommitted)
                {
                    throw new ConcurrencyConflictException(new InvalidOperationException("simulated optimistic concurrency conflict"));
                }

                _winnerCommitted = true;

                foreach (var entry in pendingEntries)
                {
                    inner.AddEntryAsync(entry, cancellationToken).GetAwaiter().GetResult();
                }

                foreach (var receipt in pendingReceipts)
                {
                    inner.AddMutationReceiptAsync(receipt, cancellationToken).GetAwaiter().GetResult();
                }

                inner.SaveChangesAsync(cancellationToken).GetAwaiter().GetResult();
            }
        }
    }

    private sealed class ScopedConflictRepository(ConcurrentLedgerStore store) : ILedgerRepository
    {
        private readonly List<LedgerEntry> _pendingEntries = [];
        private readonly List<MutationReceipt> _pendingReceipts = [];

        public Task<IReadOnlyList<HistoryAuditDto>> GetHistoryAuditAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetHistoryAuditAsync(ledgerId, cancellationToken);

        public Task<LedgerReplayData> GetReplayDataAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetReplayDataAsync(ledgerId, cancellationToken);

        public Task<LedgerReplayData> GetReplayDataReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetReplayDataReadOnlyAsync(ledgerId, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.PriceObservation>> GetSupersededPricesAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetSupersededPricesAsync(ledgerId, cancellationToken);

        public Task<CashFactTail?> GetLatestOtherCashFactAsync(Guid ledgerId, Guid entryId, DateOnly through, CancellationToken cancellationToken)
            => store.Inner.GetLatestOtherCashFactAsync(ledgerId, entryId, through, cancellationToken);

        public Task AddPriceObservationAsync(LifeUp.Domain.Assets.PriceObservation price, CancellationToken cancellationToken)
            => store.Inner.AddPriceObservationAsync(price, cancellationToken);

        public Task<LifeUp.Domain.Assets.PriceObservation?> GetLatestPriceObservationAsync(Guid ledgerId, LifeUp.Domain.Assets.AssetType assetType, Guid? positionId, CancellationToken cancellationToken)
            => store.Inner.GetLatestPriceObservationAsync(ledgerId, assetType, positionId, cancellationToken);

        public void DiscardChanges()
        {
            _pendingEntries.Clear();
            _pendingReceipts.Clear();
        }

        public Task<MutationReceipt?> FindMutationReceiptAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
        {
            lock (store.Sync)
            {
                return store.Inner.FindMutationReceiptAsync(ledgerId, requestId, cancellationToken);
            }
        }

        public Task<IReadOnlyList<MutationReceipt>> GetMutationReceiptsAsync(
            Guid ledgerId,
            string operation,
            IReadOnlyCollection<Guid> requestIds,
            CancellationToken cancellationToken)
        {
            lock (store.Sync)
            {
                return store.Inner.GetMutationReceiptsAsync(ledgerId, operation, requestIds, cancellationToken);
            }
        }

        public Task AddMutationReceiptAsync(MutationReceipt receipt, CancellationToken cancellationToken)
        {
            _pendingReceipts.Add(receipt);
            return Task.CompletedTask;
        }

        public Task<EntryTotals> GetEntryTotalsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
            => store.Inner.GetEntryTotalsAsync(ledgerId, from, to, cancellationToken);

        public Task<EntryPage> GetEntryPageAsync(Guid ledgerId, DateOnly from, DateOnly to, LedgerEntryKind? kind, string? category, string? search, int page, int pageSize, string? sort = null, CancellationToken cancellationToken = default, int? knownTotalCount = null)
            => store.Inner.GetEntryPageAsync(ledgerId, from, to, kind, category, search, page, pageSize, sort, cancellationToken, knownTotalCount);

        public Task<IReadOnlyList<EntryStatsRow>> GetEntryStatsRowsAsync(Guid ledgerId, DateOnly from, DateOnly to, DateOnly? previousFrom, DateOnly? previousTo, CancellationToken cancellationToken)
            => store.Inner.GetEntryStatsRowsAsync(ledgerId, from, to, previousFrom, previousTo, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.AssetTransaction>> GetAllAssetTransactionsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetAllAssetTransactionsAsync(ledgerId, cancellationToken);

        public Task<bool> ExistsAsync(CancellationToken cancellationToken) => store.Inner.ExistsAsync(cancellationToken);

        public Task<Ledger?> GetAsync(CancellationToken cancellationToken) => store.Inner.GetAsync(cancellationToken);

        public Task<CashReadSnapshot?> GetCashReadSnapshotAsync(DateOnly from, DateOnly through, CancellationToken cancellationToken)
            => store.Inner.GetCashReadSnapshotAsync(from, through, cancellationToken);

        public Task<ProvidentReadSnapshot?> GetProvidentReadSnapshotAsync(DateOnly through, CancellationToken cancellationToken)
            => store.Inner.GetProvidentReadSnapshotAsync(through, cancellationToken);

        public Task<Ledger?> GetForUpdateAsync(CancellationToken cancellationToken) => store.Inner.GetForUpdateAsync(cancellationToken);

        public Task AddAsync(Ledger ledger, CashAccount cashAccount, CancellationToken cancellationToken)
            => store.Inner.AddAsync(ledger, cashAccount, cancellationToken);

        public Task<LedgerEntry?> GetEntryAsync(Guid entryId, CancellationToken cancellationToken)
            => store.Inner.GetEntryAsync(entryId, cancellationToken);

        public Task<LedgerEntry?> FindEntryByRequestIdAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
        {
            lock (store.Sync)
            {
                return store.Inner.FindEntryByRequestIdAsync(ledgerId, requestId, cancellationToken);
            }
        }

        public Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
        {
            lock (store.Sync)
            {
                return store.Inner.GetEntriesAsync(ledgerId, from, to, cancellationToken);
            }
        }

        public Task AddEntryAsync(LedgerEntry entry, CancellationToken cancellationToken)
        {
            _pendingEntries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<EntryCategory>> GetCategoriesAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetCategoriesAsync(ledgerId, cancellationToken);

        public Task<IReadOnlyDictionary<(LedgerEntryKind Kind, string Category), int>> GetCategoryEntryCountsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetCategoryEntryCountsAsync(ledgerId, cancellationToken);

        public Task<int> CountCategoryEntriesAsync(Guid ledgerId, LedgerEntryKind kind, string name, CancellationToken cancellationToken)
            => store.Inner.CountCategoryEntriesAsync(ledgerId, kind, name, cancellationToken);

        public Task<EntryCategory?> GetCategoryAsync(Guid ledgerId, LedgerEntryKind kind, string name, CancellationToken cancellationToken)
            => store.Inner.GetCategoryAsync(ledgerId, kind, name, cancellationToken);

        public Task<EntryCategory?> GetCategoryForUpdateAsync(Guid ledgerId, Guid categoryId, CancellationToken cancellationToken)
            => store.Inner.GetCategoryForUpdateAsync(ledgerId, categoryId, cancellationToken);

        public Task<EntryCategory?> GetCategoryBySystemKeyAsync(Guid ledgerId, LedgerEntryKind kind, string systemKey, CancellationToken cancellationToken)
            => store.Inner.GetCategoryBySystemKeyAsync(ledgerId, kind, systemKey, cancellationToken);

        public Task AddCategoryAsync(EntryCategory category, CancellationToken cancellationToken)
            => store.Inner.AddCategoryAsync(category, cancellationToken);

        public Task AddCategoriesAsync(IReadOnlyList<EntryCategory> categories, CancellationToken cancellationToken)
            => store.Inner.AddCategoriesAsync(categories, cancellationToken);

        public void RemoveCategory(EntryCategory category) => store.Inner.RemoveCategory(category);

        public Task SaveCategoryRenameAsync(Guid ledgerId, LedgerEntryKind kind, string oldName, string newName, CancellationToken cancellationToken)
            => store.Inner.SaveCategoryRenameAsync(ledgerId, kind, oldName, newName, cancellationToken);

        public Task<IReadOnlyList<CashAdjustment>> GetCashAdjustmentsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
            => store.Inner.GetCashAdjustmentsAsync(ledgerId, from, to, cancellationToken);

        public Task AddCashAdjustmentAsync(CashAdjustment adjustment, CancellationToken cancellationToken)
            => store.Inner.AddCashAdjustmentAsync(adjustment, cancellationToken);

        public Task<LifeUp.Domain.Assets.ProvidentFundAccount?> GetProvidentFundAccountAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetProvidentFundAccountAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.ProvidentFundAccount?> GetProvidentFundAccountForUpdateAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetProvidentFundAccountForUpdateAsync(ledgerId, cancellationToken);

        public Task AddProvidentFundAccountAsync(LifeUp.Domain.Assets.ProvidentFundAccount account, CancellationToken cancellationToken)
            => store.Inner.AddProvidentFundAccountAsync(account, cancellationToken);

        public Task<LifeUp.Domain.Assets.GoldHolding?> GetGoldHoldingAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetGoldHoldingAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.GoldHolding?> GetGoldHoldingForUpdateAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetGoldHoldingForUpdateAsync(ledgerId, cancellationToken);

        public Task AddGoldHoldingAsync(LifeUp.Domain.Assets.GoldHolding holding, CancellationToken cancellationToken)
            => store.Inner.AddGoldHoldingAsync(holding, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.StockPosition>> GetStockPositionsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetStockPositionsAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.StockPosition?> GetStockPositionForUpdateAsync(Guid ledgerId, Guid positionId, CancellationToken cancellationToken)
            => store.Inner.GetStockPositionForUpdateAsync(ledgerId, positionId, cancellationToken);

        public Task<LifeUp.Domain.Assets.StockPosition?> FindStockPositionForUpdateAsync(Guid ledgerId, LifeUp.Domain.Assets.StockMarket market, string code, CancellationToken cancellationToken)
            => store.Inner.FindStockPositionForUpdateAsync(ledgerId, market, code, cancellationToken);

        public Task AddStockPositionAsync(LifeUp.Domain.Assets.StockPosition position, CancellationToken cancellationToken)
            => store.Inner.AddStockPositionAsync(position, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.FundGroup>> GetFundGroupsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetFundGroupsAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.FundGroup?> GetFundGroupForUpdateAsync(Guid ledgerId, Guid groupId, CancellationToken cancellationToken)
            => store.Inner.GetFundGroupForUpdateAsync(ledgerId, groupId, cancellationToken);

        public Task AddFundGroupAsync(LifeUp.Domain.Assets.FundGroup group, CancellationToken cancellationToken)
            => store.Inner.AddFundGroupAsync(group, cancellationToken);

        public void RemoveFundGroup(LifeUp.Domain.Assets.FundGroup group) => store.Inner.RemoveFundGroup(group);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.FundPosition>> GetFundPositionsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => store.Inner.GetFundPositionsAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.FundPosition?> GetFundPositionForUpdateAsync(Guid ledgerId, Guid positionId, CancellationToken cancellationToken)
            => store.Inner.GetFundPositionForUpdateAsync(ledgerId, positionId, cancellationToken);

        public Task AddFundPositionAsync(LifeUp.Domain.Assets.FundPosition position, CancellationToken cancellationToken)
            => store.Inner.AddFundPositionAsync(position, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.AssetTransaction>> GetAssetTransactionsAsync(Guid ledgerId, LifeUp.Domain.Assets.AssetType assetType, DateOnly? from, DateOnly? to, int take, CancellationToken cancellationToken)
            => store.Inner.GetAssetTransactionsAsync(ledgerId, assetType, from, to, take, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.AssetTransaction>> GetAssetCashTransactionsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
            => store.Inner.GetAssetCashTransactionsAsync(ledgerId, from, to, cancellationToken);

        public Task AddAssetTransactionAsync(LifeUp.Domain.Assets.AssetTransaction transaction, CancellationToken cancellationToken)
            => store.Inner.AddAssetTransactionAsync(transaction, cancellationToken);

        public Task<LifeUp.Domain.Assets.AssetTransaction?> GetAssetTransactionForUpdateAsync(Guid ledgerId, Guid transactionId, CancellationToken cancellationToken)
            => store.Inner.GetAssetTransactionForUpdateAsync(ledgerId, transactionId, cancellationToken);

        public Task<LifeUp.Domain.Assets.AssetTransaction?> FindAssetTransactionByRequestIdAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
            => store.Inner.FindAssetTransactionByRequestIdAsync(ledgerId, requestId, cancellationToken);

        public async Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            await store.CommitAsync(_pendingEntries, _pendingReceipts, cancellationToken);
            _pendingEntries.Clear();
            _pendingReceipts.Clear();
        }
    }

    private sealed class HookedLedgerRepository(FakeLedgerRepository inner) : ILedgerRepository
    {
        private int _findMutationReceiptCount;

        public Func<Guid, Guid, int, Task>? BeforeFindMutationReceiptAsync { get; set; }

        public Func<Guid, Guid, CancellationToken, Task>? BeforeHasLegacyRequestAsync { get; set; }

        public Func<Guid, DateOnly, DateOnly, CancellationToken, Task>? BeforeGetEntriesAsync { get; set; }

        public Func<CancellationToken, Task>? BeforeSaveChangesAsync { get; set; }

        public async Task<MutationReceipt?> FindMutationReceiptAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
        {
            var count = Interlocked.Increment(ref _findMutationReceiptCount);

            if (BeforeFindMutationReceiptAsync is not null)
            {
                await BeforeFindMutationReceiptAsync(ledgerId, requestId, count);
            }

            return await inner.FindMutationReceiptAsync(ledgerId, requestId, cancellationToken);
        }

        public async Task<bool> HasLegacyRequestAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
        {
            if (BeforeHasLegacyRequestAsync is not null)
            {
                await BeforeHasLegacyRequestAsync(ledgerId, requestId, cancellationToken);
            }

            return await ((ILedgerRepository)inner).HasLegacyRequestAsync(ledgerId, requestId, cancellationToken);
        }

        public async Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
        {
            if (BeforeGetEntriesAsync is not null)
            {
                await BeforeGetEntriesAsync(ledgerId, from, to, cancellationToken);
            }

            return await inner.GetEntriesAsync(ledgerId, from, to, cancellationToken);
        }

        public Task<IReadOnlyList<HistoryAuditDto>> GetHistoryAuditAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetHistoryAuditAsync(ledgerId, cancellationToken);

        public Task<LedgerReplayData> GetReplayDataAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetReplayDataAsync(ledgerId, cancellationToken);

        public Task<LedgerReplayData> GetReplayDataReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetReplayDataReadOnlyAsync(ledgerId, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.PriceObservation>> GetSupersededPricesAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetSupersededPricesAsync(ledgerId, cancellationToken);

        public Task<CashFactTail?> GetLatestOtherCashFactAsync(Guid ledgerId, Guid entryId, DateOnly through, CancellationToken cancellationToken)
            => inner.GetLatestOtherCashFactAsync(ledgerId, entryId, through, cancellationToken);

        public Task AddPriceObservationAsync(LifeUp.Domain.Assets.PriceObservation price, CancellationToken cancellationToken)
            => inner.AddPriceObservationAsync(price, cancellationToken);

        public Task<LifeUp.Domain.Assets.PriceObservation?> GetLatestPriceObservationAsync(Guid ledgerId, LifeUp.Domain.Assets.AssetType assetType, Guid? positionId, CancellationToken cancellationToken)
            => inner.GetLatestPriceObservationAsync(ledgerId, assetType, positionId, cancellationToken);

        public void DiscardChanges() => inner.DiscardChanges();

        public Task<IReadOnlyList<MutationReceipt>> GetMutationReceiptsAsync(Guid ledgerId, string operation, IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken)
            => inner.GetMutationReceiptsAsync(ledgerId, operation, requestIds, cancellationToken);

        public Task AddMutationReceiptAsync(MutationReceipt receipt, CancellationToken cancellationToken)
            => inner.AddMutationReceiptAsync(receipt, cancellationToken);

        public Task<EntryTotals> GetEntryTotalsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
            => inner.GetEntryTotalsAsync(ledgerId, from, to, cancellationToken);

        public Task<EntryPage> GetEntryPageAsync(Guid ledgerId, DateOnly from, DateOnly to, LedgerEntryKind? kind, string? category, string? search, int page, int pageSize, string? sort = null, CancellationToken cancellationToken = default, int? knownTotalCount = null)
            => inner.GetEntryPageAsync(ledgerId, from, to, kind, category, search, page, pageSize, sort, cancellationToken, knownTotalCount);

        public Task<IReadOnlyList<EntryStatsRow>> GetEntryStatsRowsAsync(Guid ledgerId, DateOnly from, DateOnly to, DateOnly? previousFrom, DateOnly? previousTo, CancellationToken cancellationToken)
            => inner.GetEntryStatsRowsAsync(ledgerId, from, to, previousFrom, previousTo, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.AssetTransaction>> GetAllAssetTransactionsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetAllAssetTransactionsAsync(ledgerId, cancellationToken);

        public Task<bool> ExistsAsync(CancellationToken cancellationToken) => inner.ExistsAsync(cancellationToken);

        public Task<Ledger?> GetAsync(CancellationToken cancellationToken) => inner.GetAsync(cancellationToken);

        public Task<CashReadSnapshot?> GetCashReadSnapshotAsync(DateOnly from, DateOnly through, CancellationToken cancellationToken)
            => inner.GetCashReadSnapshotAsync(from, through, cancellationToken);

        public Task<ProvidentReadSnapshot?> GetProvidentReadSnapshotAsync(DateOnly through, CancellationToken cancellationToken)
            => inner.GetProvidentReadSnapshotAsync(through, cancellationToken);

        public Task<Ledger?> GetForUpdateAsync(CancellationToken cancellationToken) => inner.GetForUpdateAsync(cancellationToken);

        public Task AddAsync(Ledger ledger, CashAccount cashAccount, CancellationToken cancellationToken)
            => inner.AddAsync(ledger, cashAccount, cancellationToken);

        public Task<LedgerEntry?> GetEntryAsync(Guid entryId, CancellationToken cancellationToken)
            => inner.GetEntryAsync(entryId, cancellationToken);

        public Task<LedgerEntry?> FindEntryByRequestIdAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
            => inner.FindEntryByRequestIdAsync(ledgerId, requestId, cancellationToken);

        public Task AddEntryAsync(LedgerEntry entry, CancellationToken cancellationToken)
            => inner.AddEntryAsync(entry, cancellationToken);

        public Task<IReadOnlyList<EntryCategory>> GetCategoriesAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetCategoriesAsync(ledgerId, cancellationToken);

        public Task<IReadOnlyDictionary<(LedgerEntryKind Kind, string Category), int>> GetCategoryEntryCountsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetCategoryEntryCountsAsync(ledgerId, cancellationToken);

        public Task<int> CountCategoryEntriesAsync(Guid ledgerId, LedgerEntryKind kind, string name, CancellationToken cancellationToken)
            => inner.CountCategoryEntriesAsync(ledgerId, kind, name, cancellationToken);

        public Task<EntryCategory?> GetCategoryAsync(Guid ledgerId, LedgerEntryKind kind, string name, CancellationToken cancellationToken)
            => inner.GetCategoryAsync(ledgerId, kind, name, cancellationToken);

        public Task<EntryCategory?> GetCategoryForUpdateAsync(Guid ledgerId, Guid categoryId, CancellationToken cancellationToken)
            => inner.GetCategoryForUpdateAsync(ledgerId, categoryId, cancellationToken);

        public Task<EntryCategory?> GetCategoryBySystemKeyAsync(Guid ledgerId, LedgerEntryKind kind, string systemKey, CancellationToken cancellationToken)
            => inner.GetCategoryBySystemKeyAsync(ledgerId, kind, systemKey, cancellationToken);

        public Task AddCategoryAsync(EntryCategory category, CancellationToken cancellationToken)
            => inner.AddCategoryAsync(category, cancellationToken);

        public Task AddCategoriesAsync(IReadOnlyList<EntryCategory> categories, CancellationToken cancellationToken)
            => inner.AddCategoriesAsync(categories, cancellationToken);

        public void RemoveCategory(EntryCategory category) => inner.RemoveCategory(category);

        public Task SaveCategoryRenameAsync(Guid ledgerId, LedgerEntryKind kind, string oldName, string newName, CancellationToken cancellationToken)
            => inner.SaveCategoryRenameAsync(ledgerId, kind, oldName, newName, cancellationToken);

        public Task<IReadOnlyList<CashAdjustment>> GetCashAdjustmentsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
            => inner.GetCashAdjustmentsAsync(ledgerId, from, to, cancellationToken);

        public Task AddCashAdjustmentAsync(CashAdjustment adjustment, CancellationToken cancellationToken)
            => inner.AddCashAdjustmentAsync(adjustment, cancellationToken);

        public Task<LifeUp.Domain.Assets.ProvidentFundAccount?> GetProvidentFundAccountAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetProvidentFundAccountAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.ProvidentFundAccount?> GetProvidentFundAccountForUpdateAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetProvidentFundAccountForUpdateAsync(ledgerId, cancellationToken);

        public Task AddProvidentFundAccountAsync(LifeUp.Domain.Assets.ProvidentFundAccount account, CancellationToken cancellationToken)
            => inner.AddProvidentFundAccountAsync(account, cancellationToken);

        public Task<LifeUp.Domain.Assets.GoldHolding?> GetGoldHoldingAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetGoldHoldingAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.GoldHolding?> GetGoldHoldingForUpdateAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetGoldHoldingForUpdateAsync(ledgerId, cancellationToken);

        public Task AddGoldHoldingAsync(LifeUp.Domain.Assets.GoldHolding holding, CancellationToken cancellationToken)
            => inner.AddGoldHoldingAsync(holding, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.StockPosition>> GetStockPositionsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetStockPositionsAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.StockPosition?> GetStockPositionForUpdateAsync(Guid ledgerId, Guid positionId, CancellationToken cancellationToken)
            => inner.GetStockPositionForUpdateAsync(ledgerId, positionId, cancellationToken);

        public Task<LifeUp.Domain.Assets.StockPosition?> FindStockPositionForUpdateAsync(Guid ledgerId, LifeUp.Domain.Assets.StockMarket market, string code, CancellationToken cancellationToken)
            => inner.FindStockPositionForUpdateAsync(ledgerId, market, code, cancellationToken);

        public Task AddStockPositionAsync(LifeUp.Domain.Assets.StockPosition position, CancellationToken cancellationToken)
            => inner.AddStockPositionAsync(position, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.FundGroup>> GetFundGroupsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetFundGroupsAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.FundGroup?> GetFundGroupForUpdateAsync(Guid ledgerId, Guid groupId, CancellationToken cancellationToken)
            => inner.GetFundGroupForUpdateAsync(ledgerId, groupId, cancellationToken);

        public Task AddFundGroupAsync(LifeUp.Domain.Assets.FundGroup group, CancellationToken cancellationToken)
            => inner.AddFundGroupAsync(group, cancellationToken);

        public void RemoveFundGroup(LifeUp.Domain.Assets.FundGroup group) => inner.RemoveFundGroup(group);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.FundPosition>> GetFundPositionsAsync(Guid ledgerId, CancellationToken cancellationToken)
            => inner.GetFundPositionsAsync(ledgerId, cancellationToken);

        public Task<LifeUp.Domain.Assets.FundPosition?> GetFundPositionForUpdateAsync(Guid ledgerId, Guid positionId, CancellationToken cancellationToken)
            => inner.GetFundPositionForUpdateAsync(ledgerId, positionId, cancellationToken);

        public Task AddFundPositionAsync(LifeUp.Domain.Assets.FundPosition position, CancellationToken cancellationToken)
            => inner.AddFundPositionAsync(position, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.AssetTransaction>> GetAssetTransactionsAsync(Guid ledgerId, LifeUp.Domain.Assets.AssetType assetType, DateOnly? from, DateOnly? to, int take, CancellationToken cancellationToken)
            => inner.GetAssetTransactionsAsync(ledgerId, assetType, from, to, take, cancellationToken);

        public Task<IReadOnlyList<LifeUp.Domain.Assets.AssetTransaction>> GetAssetCashTransactionsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
            => inner.GetAssetCashTransactionsAsync(ledgerId, from, to, cancellationToken);

        public Task AddAssetTransactionAsync(LifeUp.Domain.Assets.AssetTransaction transaction, CancellationToken cancellationToken)
            => inner.AddAssetTransactionAsync(transaction, cancellationToken);

        public Task<LifeUp.Domain.Assets.AssetTransaction?> GetAssetTransactionForUpdateAsync(Guid ledgerId, Guid transactionId, CancellationToken cancellationToken)
            => inner.GetAssetTransactionForUpdateAsync(ledgerId, transactionId, cancellationToken);

        public Task<LifeUp.Domain.Assets.AssetTransaction?> FindAssetTransactionByRequestIdAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
            => inner.FindAssetTransactionByRequestIdAsync(ledgerId, requestId, cancellationToken);

        public async Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (BeforeSaveChangesAsync is not null)
            {
                await BeforeSaveChangesAsync(cancellationToken);
            }

            await inner.SaveChangesAsync(cancellationToken);
        }
    }

    private sealed class FakeModelClient : IQuickEntryModelClient
    {
        public QuickEntryModelInput? LastInput { get; private set; }

        public QuickEntryModelCandidate NextCandidate { get; set; } =
            new("unknown", null, null, null, null, null, null);

        public int CallCount { get; set; }

        public Task<QuickEntryModelCandidate> ParseAsync(QuickEntryModelInput input, CancellationToken cancellationToken)
        {
            CallCount++;
            LastInput = input;
            return Task.FromResult(NextCandidate);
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

    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        public void Advance(TimeSpan delta)
        {
            _now = _now.Add(delta);
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _now;
        }
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return handler(request, cancellationToken);
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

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
            Messages.Add(formatter(state, exception));
        }
    }
}
