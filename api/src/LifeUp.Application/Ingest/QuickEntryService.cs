using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Mutations;
using LifeUp.Domain.Ledgers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LifeUp.Application.Ingest;

/// <summary>
/// 快捷指令自动记账应用服务。
/// 负责输入脱敏、动态分类与脱敏历史参考组装、意图拦截、预览签名绑定、防重与写入复用。
/// </summary>
public sealed class QuickEntryService
{
    private const int MaxMerchantHints = 20;
    private const int MinimumMerchantHintCount = 2;
    private const int MaxMerchantHintCandidateRequestIds = 1000;
    private const int MerchantHintReceiptBatchSize = 200;
    private const int MaxReasonLength = 80;
    private const int MaxApplePayIdentifierLength = 128;
    private const string OcrNotePrefix = "截图记账";
    private const string ApplePayNotePrefix = "Apple Pay";
    /// <summary>快捷指令自动记账专属的 MutationReceipt 操作编码，用于与普通手动/计划入账区分。</summary>
    public const string QuickEntryCreateOperation = "quick-entry.create";

    private readonly ILedgerRepository _ledgerRepository;
    private readonly LedgerEntryService _ledgerEntryService;
    private readonly BusinessDateProvider _businessDateProvider;
    private readonly IQuickEntryModelClient _modelClient;
    private readonly IOptionsMonitor<QuickEntryOptions> _optionsMonitor;
    private readonly ILogger<QuickEntryService> _logger;

    public QuickEntryService(
        ILedgerRepository ledgerRepository,
        LedgerEntryService ledgerEntryService,
        BusinessDateProvider businessDateProvider,
        IQuickEntryModelClient modelClient,
        IOptionsMonitor<QuickEntryOptions> optionsMonitor,
        ILogger<QuickEntryService> logger)
    {
        _ledgerRepository = ledgerRepository;
        _ledgerEntryService = ledgerEntryService;
        _businessDateProvider = businessDateProvider;
        _modelClient = modelClient;
        _optionsMonitor = optionsMonitor;
        _logger = logger;
    }

    /// <summary>
    /// 解析 OCR 文本并返回带 HMAC 签名绑定的预览候选；不写入账本。
    /// </summary>
    public async Task<QuickEntryOutcome<QuickEntryParseResponse>> ParseOcrAsync(
        QuickEntryParseRequest? request,
        CancellationToken cancellationToken)
    {
        var options = _optionsMonitor.CurrentValue;

        if (request is null || string.IsNullOrWhiteSpace(request.OcrText))
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
                new QuickEntryParseResponse(QuickEntryStatusCodes.Skipped, "未识别到文字，已跳过。"));
        }

        if (request.OcrText.Length > options.MaxTextLength)
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Invalid(
                $"识别文本超过 {options.MaxTextLength} 字上限，请重新截取交易页面。");
        }

        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);

        if (ledger is null)
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.NotFound("账本尚未初始化，请先在应用内完成初始化。");
        }

        var sanitizedText = QuickEntrySanitizer.Redact(request.OcrText);

        if (string.IsNullOrWhiteSpace(sanitizedText))
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
                new QuickEntryParseResponse(QuickEntryStatusCodes.Skipped, "未识别到有效交易文本，已跳过。"));
        }

        var blockedReason = QuickEntrySanitizer.DetectBlockedReason(sanitizedText);

        if (blockedReason is not null)
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
                new QuickEntryParseResponse(QuickEntryStatusCodes.Blocked, blockedReason));
        }

        var today = _businessDateProvider.Today;
        var activeCategories = await LoadActiveLeafCategoriesAsync(ledger.Id, cancellationToken);

        if (activeCategories.Count == 0)
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Invalid("账本中没有可用的二级分类。");
        }

        var merchantHints = await LoadMerchantHintsAsync(
            ledger.Id,
            today,
            options.MerchantHistoryDays,
            activeCategories,
            cancellationToken);
        var modelInput = new QuickEntryModelInput(
            QuickEntryMode.OcrPreview,
            sanitizedText,
            FixedAmount: null,
            today,
            activeCategories,
            merchantHints);

        QuickEntryModelCandidate candidate;

        try
        {
            candidate = await _modelClient.ParseAsync(modelInput, cancellationToken);
        }
        catch (QuickEntryModelException exception)
        {
            _logger.LogWarning("快捷指令 OCR 解析模型调用失败：{FailureCategory}", exception.GetType().Name);
            return QuickEntryOutcome<QuickEntryParseResponse>.UpstreamError("智能识别服务暂时不可用，请稍后重试。");
        }

        var intentDecision = EvaluateIntent(candidate.Intent, candidate.Reason);

        if (intentDecision.Status == QuickEntryStatusCodes.Blocked)
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
                new QuickEntryParseResponse(QuickEntryStatusCodes.Blocked, intentDecision.Message));
        }

        if (intentDecision.Kind is not LedgerEntryKind kind)
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
                new QuickEntryParseResponse(QuickEntryStatusCodes.Skipped, intentDecision.Message));
        }

        if (candidate.Amount is not decimal amount || !IsValidAmount(amount))
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
                new QuickEntryParseResponse(QuickEntryStatusCodes.Skipped, "未识别到有效金额，已跳过。"));
        }

        var businessDate = candidate.BusinessDate ?? today;

        if (businessDate == default || businessDate > today)
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
                new QuickEntryParseResponse(QuickEntryStatusCodes.Skipped, "识别到的日期无效或晚于今天，已跳过。"));
        }

        var availableCategories = activeCategories
            .Where(item => item.Kind == kind)
            .Select(item => item.Name)
            .ToList();

        if (availableCategories.Count == 0)
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
                new QuickEntryParseResponse(QuickEntryStatusCodes.Skipped, "当前收支方向没有可用的二级分类，已跳过。"));
        }

        var merchant = QuickEntrySanitizer.SanitizeMerchant(candidate.Merchant);

        if (string.IsNullOrWhiteSpace(merchant))
        {
            merchant = QuickEntrySanitizer.UnknownMerchant;
        }

        var note = BuildNote(OcrNotePrefix, merchant);
        var matchedCategory = MatchCategoryName(candidate.Category, availableCategories);
        var selectedCategory = matchedCategory ?? availableCategories[0];
        var categoryNotice = matchedCategory is null
            ? $"（模型未命中现有分类，已暂选「{selectedCategory}」，请核对或改分类）"
            : string.Empty;

        var utcNow = _businessDateProvider.UtcNow;
        var duplicate = await FindRecentDuplicateAsync(
            ledger.Id,
            kind,
            businessDate,
            amount,
            utcNow,
            options.DuplicateWindowMinutes,
            cancellationToken);

        if (duplicate is not null)
        {
            return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
                new QuickEntryParseResponse(
                    QuickEntryStatusCodes.Duplicate,
                    $"5 分钟内已有一笔同日同金额记录（{duplicate.Category} · ¥{amount:0.00}），已跳过避免重复入账。",
                    Duplicate: duplicate));
        }

        var expiresAt = utcNow.AddMinutes(Math.Max(1, options.PreviewTtlMinutes));
        var commitRequestId = Guid.NewGuid();
        var previewPayload = new QuickEntryPreviewPayload(
            ledger.Id,
            commitRequestId,
            kind,
            amount,
            businessDate,
            merchant,
            note,
            selectedCategory,
            utcNow,
            expiresAt,
            Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));

        var tokenService = new QuickEntryPreviewTokenService(options);
        var previewToken = tokenService.Issue(previewPayload);
        var kindLabel = kind == LedgerEntryKind.Income ? "收入" : "支出";
        var message = $"待确认{kindLabel}：¥{amount:0.00} · {merchant} · {selectedCategory}（{businessDate:yyyy-MM-dd}）{categoryNotice}";

        return QuickEntryOutcome<QuickEntryParseResponse>.Ok(
            new QuickEntryParseResponse(
                QuickEntryStatusCodes.Ready,
                message,
                previewToken,
                expiresAt,
                new QuickEntryCandidateDto(
                    kind,
                    amount,
                    businessDate,
                    selectedCategory,
                    merchant,
                    note,
                    candidate.Confidence),
                availableCategories,
                Duplicate: null,
                RequestId: commitRequestId));
    }

    /// <summary>
    /// 校验预览令牌并写入账本（通过 <c>quick-entry.create</c> 收据标记来源，复用事务内防重校验）。
    /// </summary>
    public async Task<QuickEntryOutcome<QuickEntryWriteResponse>> CommitPreviewAsync(
        QuickEntryCommitRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Invalid("确认请求为空。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Invalid("请求标识 RequestId 无效。");
        }

        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);

        if (ledger is null)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.NotFound("账本尚未初始化。");
        }

        var options = _optionsMonitor.CurrentValue;
        var tokenService = new QuickEntryPreviewTokenService(options);
        var utcNow = _businessDateProvider.UtcNow;

        if (!tokenService.TryValidate(request.PreviewToken, ledger.Id, utcNow, out var payload, out var tokenError)
            || payload is null)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict(tokenError);
        }

        if (request.RequestId != payload.RequestId)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict("确认请求标识与预览不一致，请重新识别。");
        }

        if (request.ExpectedKind is LedgerEntryKind expectedKind && expectedKind != payload.Kind)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict("确认方向与预览不一致，请重新识别。");
        }

        if (request.ExpectedAmount is decimal expectedAmount && expectedAmount != payload.Amount)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict("确认金额与预览不一致，请重新识别。");
        }

        if (request.ExpectedBusinessDate is DateOnly expectedDate && expectedDate != payload.BusinessDate)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict("确认日期与预览不一致，请重新识别。");
        }

        var activeCategories = await LoadActiveLeafCategoriesAsync(ledger.Id, cancellationToken);
        var allowedCategories = activeCategories
            .Where(item => item.Kind == payload.Kind)
            .Select(item => item.Name)
            .ToList();

        var requestedCategory = string.IsNullOrWhiteSpace(request.Category)
            ? payload.SuggestedCategory
            : request.Category.Trim();

        var finalCategory = MatchCategoryName(requestedCategory, allowedCategories);

        if (finalCategory is null)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Invalid("所选分类无效或已停用，请重新选择二级分类。");
        }

        var safeNote = payload.Note;

        return await WriteWithDedupAsync(
            ledger.Id,
            payload.Kind,
            finalCategory,
            payload.Amount,
            payload.BusinessDate,
            safeNote,
            payload.RequestId,
            options.DuplicateWindowMinutes,
            cancellationToken);
    }

    /// <summary>
    /// Apple Pay 交易一步自动入账。金额严格采用系统传入值，信息缺失或判定非消费则跳过/拦截。
    /// </summary>
    public async Task<QuickEntryOutcome<QuickEntryWriteResponse>> RecordApplePayAsync(
        QuickEntryApplePayRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || request.Amount is not decimal systemAmount || string.IsNullOrWhiteSpace(request.Merchant))
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
                new QuickEntryWriteResponse(
                    QuickEntryStatusCodes.Skipped,
                    "Apple Pay 缺少交易金额或商户信息，已跳过。"));
        }

        if (!IsValidAmount(systemAmount))
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Invalid("交易金额无效（须大于 0 且最多两位小数）。");
        }

        var rawMerchant = request.Merchant.Trim();
        var normalizedMerchant = QuickEntrySanitizer.NormalizeMerchant(rawMerchant);

        if (string.IsNullOrWhiteSpace(normalizedMerchant))
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
                new QuickEntryWriteResponse(
                    QuickEntryStatusCodes.Skipped,
                    "商户信息脱敏后为空，已跳过。"));
        }

        var today = _businessDateProvider.Today;
        var businessDate = request.BusinessDate ?? today;

        if (businessDate == default || businessDate > today)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Invalid("交易日期无效或晚于今天。");
        }

        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);

        if (ledger is null)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.NotFound("账本尚未初始化。");
        }

        // 拦截规则必须基于脱敏后未截断的完整商户文本检查，防止关键词落在展示截断线之后被绕过。
        var blockedReason = QuickEntrySanitizer.DetectBlockedReason(normalizedMerchant);

        if (blockedReason is not null)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
                new QuickEntryWriteResponse(QuickEntryStatusCodes.Blocked, blockedReason));
        }

        if (!TryResolveApplePayRequestId(request.RequestId, request.TransactionId, out var requestId, out var idError))
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Invalid(idError);
        }

        var options = _optionsMonitor.CurrentValue;
        var sanitizedMerchant = QuickEntrySanitizer.TruncateMerchant(normalizedMerchant);
        var expectedNote = BuildNote(ApplePayNotePrefix, sanitizedMerchant);
        // 指纹绑定完整原始交易身份（去首尾空格的原始商户、金额、日期与请求标识，不含模型方向/分类），
        // 原始敏感文本仅参与哈希，不落库、不入日志、不外发。
        var identityRequest = BuildApplePayIdentity(ledger.Id, requestId, systemAmount, businessDate, rawMerchant);
        var expectedFingerprint = MutationExecutor.ComputeFingerprint(identityRequest);

        // 在调用模型前仅凭完整收据与原始交易指纹核验来源和内容，避免截断/脱敏碰撞或跨来源回放泄露账目。
        var (existingReceipt, isLegacyWithoutReceipt) = await FindReceiptWithLegacyCheckAsync(
            ledger.Id,
            requestId,
            cancellationToken);

        if (existingReceipt is not null)
        {
            return BuildVerifiedApplePayReplay(
                existingReceipt,
                ledger.Id,
                expectedFingerprint,
                systemAmount,
                businessDate,
                expectedNote);
        }

        if (isLegacyWithoutReceipt)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict("请求标识已用于其他内容。");
        }

        var activeCategories = await LoadActiveLeafCategoriesAsync(ledger.Id, cancellationToken);

        if (activeCategories.Count == 0)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Invalid("账本中没有可用的二级分类。");
        }

        var merchantHints = await LoadMerchantHintsAsync(
            ledger.Id,
            today,
            options.MerchantHistoryDays,
            activeCategories,
            cancellationToken);
        var modelInput = new QuickEntryModelInput(
            QuickEntryMode.ApplePay,
            sanitizedMerchant,
            systemAmount,
            today,
            activeCategories,
            merchantHints);

        QuickEntryModelCandidate candidate;

        try
        {
            candidate = await _modelClient.ParseAsync(modelInput, cancellationToken);
        }
        catch (QuickEntryModelException exception)
        {
            _logger.LogWarning("快捷指令 Apple Pay 分类模型调用失败：{FailureCategory}", exception.GetType().Name);
            return QuickEntryOutcome<QuickEntryWriteResponse>.UpstreamError("智能分类服务暂时不可用，未写入账本。");
        }

        var intentDecision = EvaluateIntent(candidate.Intent, candidate.Reason);

        if (intentDecision.Status == QuickEntryStatusCodes.Blocked)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
                new QuickEntryWriteResponse(QuickEntryStatusCodes.Blocked, intentDecision.Message));
        }

        if (intentDecision.Kind is not LedgerEntryKind kind)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
                new QuickEntryWriteResponse(QuickEntryStatusCodes.Skipped, intentDecision.Message));
        }

        var availableCategories = activeCategories
            .Where(item => item.Kind == kind)
            .Select(item => item.Name)
            .ToList();

        var matchedCategory = MatchCategoryName(candidate.Category, availableCategories);

        if (matchedCategory is null)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
                new QuickEntryWriteResponse(
                    QuickEntryStatusCodes.Skipped,
                    "未匹配到有效二级分类，已跳过未入账。"));
        }

        // Apple Pay 金额严格以系统传入值为准，忽略模型可能返回的金额；
        // 指纹绑定完整原始交易身份（不含模型分类），避免并发分类漂移 409 与展示文本碰撞误回放。
        var writeOutcome = await WriteWithDedupAsync(
            ledger.Id,
            kind,
            matchedCategory,
            systemAmount,
            businessDate,
            expectedNote,
            requestId,
            options.DuplicateWindowMinutes,
            cancellationToken,
            identityRequest);

        if (writeOutcome.Outcome != QuickEntryOutcomeKind.Conflict)
        {
            return writeOutcome;
        }

        // 若并发写入因重试上限等原因返回 Conflict，重读收据（含遗留并发检查）并按原始交易指纹与来源核验后回放；
        // 异商户（含截断/脱敏碰撞）、异金额、异日期或跨入口仍保持 409。
        var (conflictedReceipt, isLegacyConflict) = await FindReceiptWithLegacyCheckAsync(
            ledger.Id,
            requestId,
            cancellationToken);

        if (conflictedReceipt is null || isLegacyConflict)
        {
            return writeOutcome;
        }

        return BuildVerifiedApplePayReplay(
            conflictedReceipt,
            ledger.Id,
            expectedFingerprint,
            systemAmount,
            businessDate,
            expectedNote);
    }

    private async Task<QuickEntryOutcome<QuickEntryWriteResponse>> WriteWithDedupAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string category,
        decimal amount,
        DateOnly businessDate,
        string safeNote,
        Guid requestId,
        int duplicateWindowMinutes,
        CancellationToken cancellationToken,
        object? fingerprintRequest = null)
    {
        var createRequest = new CreateLedgerEntryRequest(
            kind,
            category,
            amount,
            businessDate,
            safeNote,
            requestId);
        var identityRequest = fingerprintRequest ?? createRequest;

        // 五分钟防重必须在 MutationExecutor 每次写入尝试（含并发冲突重试）内重查，
        // 且仅在收据不存在时执行，确保同 RequestId 仍按幂等回放。
        var (operationResult, duplicate) = await _ledgerEntryService.CreateWithGuardAsync(
            createRequest,
            LedgerEntrySource.Automatic,
            QuickEntryCreateOperation,
            (targetLedger, token) => FindRecentDuplicateAsync(
                targetLedger.Id,
                kind,
                businessDate,
                amount,
                _businessDateProvider.UtcNow,
                duplicateWindowMinutes,
                token),
            cancellationToken,
            identityRequest);

        if (duplicate is not null)
        {
            // 防重查询可能命中在 MutationExecutor 预查之后才提交的同 RequestId 记录，
            // 需先复核收据与历史记录，避免将幂等回放或异内容冲突误报为 duplicate。
            return await ResolveDuplicateOrSameRequestAsync(
                ledgerId,
                createRequest,
                identityRequest,
                safeNote,
                duplicate,
                cancellationToken);
        }

        return operationResult.Status switch
        {
            EntryOperationStatus.Created => QuickEntryOutcome<QuickEntryWriteResponse>.Created(
                MapWriteResponse(QuickEntryStatusCodes.Recorded, "已记账", operationResult.Result!.Entry, safeNote, false)),
            EntryOperationStatus.Success => QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
                MapWriteResponse(QuickEntryStatusCodes.Replayed, "该请求已入账，未重复记账", operationResult.Result!.Entry, safeNote, true)),
            EntryOperationStatus.Conflict => QuickEntryOutcome<QuickEntryWriteResponse>.Conflict(
                operationResult.Errors.FirstOrDefault() ?? "请求标识冲突，未写入账本。"),
            EntryOperationStatus.NotFound => QuickEntryOutcome<QuickEntryWriteResponse>.NotFound(
                operationResult.Errors.FirstOrDefault() ?? "账本尚未初始化。"),
            EntryOperationStatus.Invalid => QuickEntryOutcome<QuickEntryWriteResponse>.Invalid(
                string.Join(" ", operationResult.Errors)),
            _ => throw new InvalidOperationException("未知的快捷记账写入结果。")
        };
    }

    private async Task<QuickEntryOutcome<QuickEntryWriteResponse>> ResolveDuplicateOrSameRequestAsync(
        Guid ledgerId,
        CreateLedgerEntryRequest createRequest,
        object identityRequest,
        string safeNote,
        QuickEntryDuplicateDto duplicate,
        CancellationToken cancellationToken)
    {
        var (existingReceipt, isLegacyWithoutReceipt) = await FindReceiptWithLegacyCheckAsync(
            ledgerId,
            createRequest.RequestId,
            cancellationToken);

        if (existingReceipt is not null)
        {
            var expectedFingerprint = MutationExecutor.ComputeFingerprint(identityRequest);

            if (existingReceipt.LedgerId != ledgerId
                || !string.Equals(existingReceipt.Operation, QuickEntryCreateOperation, StringComparison.Ordinal)
                || !string.Equals(existingReceipt.Fingerprint, expectedFingerprint, StringComparison.Ordinal)
                || !TryGetVerifiedQuickEntryReceipt(existingReceipt, ledgerId, out var originalEntry)
                || originalEntry is null
                || originalEntry.Amount != createRequest.Amount
                || originalEntry.BusinessDate != createRequest.BusinessDate
                || !string.Equals(originalEntry.Note, safeNote, StringComparison.Ordinal))
            {
                return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict("该请求标识已用于其他内容，请核对原记录后重新操作。");
            }

            return QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
                MapWriteResponse(QuickEntryStatusCodes.Replayed, "该请求已入账，未重复记账", originalEntry, safeNote, true));
        }

        if (isLegacyWithoutReceipt)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict("该历史请求已入账，缺少完整请求快照，请查看原记录，勿重复保存。");
        }

        return QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
            new QuickEntryWriteResponse(
                QuickEntryStatusCodes.Duplicate,
                $"5 分钟内已有一笔同日同金额记录（{duplicate.Category} · ¥{createRequest.Amount:0.00}），已跳过避免重复入账。",
                Duplicate: duplicate));
    }

    private async Task<(MutationReceipt? Receipt, bool IsLegacyWithoutReceipt)> FindReceiptWithLegacyCheckAsync(
        Guid ledgerId,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        var receipt = await _ledgerRepository.FindMutationReceiptAsync(ledgerId, requestId, cancellationToken);

        if (receipt is not null)
        {
            return (receipt, false);
        }

        if (!await _ledgerRepository.HasLegacyRequestAsync(ledgerId, requestId, cancellationToken))
        {
            return (null, false);
        }

        // 参照 MutationExecutor：另一请求可能在首次查收据与历史查询之间提交记录及收据，
        // 重读一次收据以便核验回放或确认异内容冲突，避免将并发同 ID 请求误判为历史无快照冲突。
        receipt = await _ledgerRepository.FindMutationReceiptAsync(ledgerId, requestId, cancellationToken);
        return receipt is null ? (null, true) : (receipt, false);
    }

    private static QuickEntryOutcome<QuickEntryWriteResponse> BuildVerifiedApplePayReplay(
        MutationReceipt receipt,
        Guid expectedLedgerId,
        string expectedFingerprint,
        decimal expectedAmount,
        DateOnly expectedBusinessDate,
        string expectedNote)
    {
        if (!TryGetVerifiedQuickEntryReceipt(receipt, expectedLedgerId, out var originalEntry)
            || originalEntry is null)
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict("请求标识已用于其他内容。");
        }

        if (!string.Equals(receipt.Fingerprint, expectedFingerprint, StringComparison.Ordinal)
            || originalEntry.Amount != expectedAmount
            || originalEntry.BusinessDate != expectedBusinessDate
            || !string.Equals(originalEntry.Note, expectedNote, StringComparison.Ordinal))
        {
            return QuickEntryOutcome<QuickEntryWriteResponse>.Conflict("请求标识已用于其他内容。");
        }

        return QuickEntryOutcome<QuickEntryWriteResponse>.Ok(
            MapWriteResponse(QuickEntryStatusCodes.Replayed, "该请求已入账，未重复记账", originalEntry, expectedNote, true));
    }

    private static QuickEntryApplePayIdentity BuildApplePayIdentity(
        Guid ledgerId,
        Guid requestId,
        decimal systemAmount,
        DateOnly businessDate,
        string rawMerchant)
    {
        return new QuickEntryApplePayIdentity(
            "apple-pay",
            ledgerId,
            requestId,
            systemAmount.ToString("0.00", CultureInfo.InvariantCulture),
            businessDate,
            rawMerchant.Trim());
    }

    private static bool TryGetVerifiedQuickEntryReceipt(
        MutationReceipt receipt,
        Guid expectedLedgerId,
        out LedgerEntryDto? originalEntry)
    {
        originalEntry = null;

        if (receipt.LedgerId != expectedLedgerId
            || !string.Equals(receipt.Operation, QuickEntryCreateOperation, StringComparison.Ordinal))
        {
            return false;
        }

        EntryOperationResult? recordedResult;

        try
        {
            recordedResult = JsonSerializer.Deserialize<EntryOperationResult>(receipt.ResponseJson, MutationExecutor.JsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        var entry = recordedResult?.Result?.Entry;

        if (entry is null
            || entry.Source != LedgerEntrySource.Automatic
            || entry.Status != LedgerEntryStatus.Active)
        {
            return false;
        }

        originalEntry = entry;
        return true;
    }

    internal static bool TryResolveApplePayRequestId(
        string? rawRequestId,
        string? rawTransactionId,
        out Guid requestId,
        out string error)
    {
        requestId = Guid.Empty;
        error = string.Empty;

        var normalizedRequestId = rawRequestId?.Trim();
        var normalizedTransactionId = rawTransactionId?.Trim();
        var hasRequestId = !string.IsNullOrEmpty(normalizedRequestId);
        var hasTransactionId = !string.IsNullOrEmpty(normalizedTransactionId);

        if (!hasRequestId && !hasTransactionId)
        {
            requestId = Guid.NewGuid();
            return true;
        }

        Guid? parsedRequestId = null;
        Guid? parsedTransactionId = null;

        if (hasRequestId)
        {
            if (!TryNormalizeApplePayIdentifier(normalizedRequestId!, out var resolved, out error))
            {
                return false;
            }

            parsedRequestId = resolved;
        }

        if (hasTransactionId)
        {
            if (!TryNormalizeApplePayIdentifier(normalizedTransactionId!, out var resolved, out error))
            {
                return false;
            }

            parsedTransactionId = resolved;
        }

        if (parsedRequestId is Guid first && parsedTransactionId is Guid second && first != second)
        {
            error = "请求标识 requestId 与 transactionId 不一致。";
            return false;
        }

        requestId = parsedRequestId ?? parsedTransactionId!.Value;
        return true;
    }

    private static bool TryNormalizeApplePayIdentifier(string normalized, out Guid requestId, out string error)
    {
        requestId = Guid.Empty;
        error = string.Empty;

        if (normalized.Length > MaxApplePayIdentifierLength || normalized.Any(char.IsControl))
        {
            error = "请求标识格式无效。";
            return false;
        }

        if (Guid.TryParse(normalized, out var parsedGuid))
        {
            if (parsedGuid == Guid.Empty)
            {
                error = "请求标识无效。";
                return false;
            }

            requestId = parsedGuid;
            return true;
        }

        // 使用独立命名空间派生确定性 GUID，避免非 UUID 交易标识与其他来源冲突。
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"lifeup:quick-entry:apple-pay:{normalized}"));
        requestId = new Guid(hash.AsSpan(0, 16));
        return true;
    }

    private async Task<QuickEntryDuplicateDto?> FindRecentDuplicateAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        DateOnly businessDate,
        decimal amount,
        DateTimeOffset utcNow,
        int windowMinutes,
        CancellationToken cancellationToken)
    {
        var cutoff = utcNow.AddMinutes(-Math.Max(1, windowMinutes));
        var upperBound = utcNow.AddMinutes(1);
        var entries = await _ledgerRepository.GetEntriesAsync(ledgerId, businessDate, businessDate, cancellationToken);

        var match = entries.FirstOrDefault(entry =>
            entry.Status == LedgerEntryStatus.Active
            && entry.Source != LedgerEntrySource.MonthlyImport
            && entry.Kind == kind
            && entry.Amount == amount
            && entry.CreatedAt >= cutoff
            && entry.CreatedAt <= upperBound);

        if (match is null)
        {
            return null;
        }

        return new QuickEntryDuplicateDto(match.Id, match.Category, match.CreatedAt);
    }

    private async Task<IReadOnlyList<QuickEntryCategoryOption>> LoadActiveLeafCategoriesAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        var categories = await _ledgerRepository.GetCategoriesReadOnlyAsync(ledgerId, cancellationToken);
        var activeGroups = categories
            .Where(category => category.IsGroup && category.IsActive)
            .ToDictionary(category => category.Id, category => category.Name);

        return categories
            .Where(category => !category.IsGroup && category.IsActive)
            .Where(category => category.ParentId is null || activeGroups.ContainsKey(category.ParentId.Value))
            .OrderBy(category => category.Kind)
            .ThenBy(category => category.SortOrder)
            .ThenBy(category => category.Name, StringComparer.Ordinal)
            .Select(category => new QuickEntryCategoryOption(
                category.Kind,
                category.Name,
                category.ParentId is Guid parentId ? activeGroups.GetValueOrDefault(parentId) : null))
            .ToList();
    }

    private async Task<IReadOnlyList<QuickEntryMerchantHint>> LoadMerchantHintsAsync(
        Guid ledgerId,
        DateOnly today,
        int historyDays,
        IReadOnlyList<QuickEntryCategoryOption> activeCategories,
        CancellationToken cancellationToken)
    {
        var activeCategoryKeys = activeCategories
            .Select(category => (category.Kind, category.Name))
            .ToHashSet();
        var lookbackDays = Math.Clamp(historyDays, 1, 365);
        var from = today.AddDays(-(lookbackDays - 1));
        var entries = await _ledgerRepository.GetEntriesAsync(ledgerId, from, today, cancellationToken);

        var rawCandidates = new List<(LedgerEntry Entry, string Merchant)>();
        var rawCounts = new Dictionary<(LedgerEntryKind Kind, string Merchant, string Category), int>();

        foreach (var entry in entries)
        {
            if (entry.Status != LedgerEntryStatus.Active
                || entry.Source != LedgerEntrySource.Automatic
                || entry.RequestId == Guid.Empty)
            {
                continue;
            }

            if (!activeCategoryKeys.Contains((entry.Kind, entry.Category))
                || !HasQuickEntryNotePrefix(entry.Note))
            {
                continue;
            }

            var merchant = QuickEntrySanitizer.ExtractMerchantHint(entry.Note);

            if (merchant is null)
            {
                continue;
            }

            rawCandidates.Add((entry, merchant));
            var key = (entry.Kind, merchant, entry.Category);
            rawCounts[key] = rawCounts.GetValueOrDefault(key) + 1;
        }

        // 先按原始频次裁剪（不足 2 次的组即便有收据也无法满足高频阈值），并限制批量收据查询规模。
        var prunedCandidates = new List<(LedgerEntry Entry, string Merchant)>();
        var candidateRequestIds = new List<Guid>();
        var seenRequestIds = new HashSet<Guid>();

        foreach (var candidate in rawCandidates)
        {
            var key = (candidate.Entry.Kind, candidate.Merchant, candidate.Entry.Category);

            if (rawCounts.GetValueOrDefault(key) < MinimumMerchantHintCount)
            {
                continue;
            }

            if (!seenRequestIds.Add(candidate.Entry.RequestId))
            {
                continue;
            }

            if (candidateRequestIds.Count >= MaxMerchantHintCandidateRequestIds)
            {
                break;
            }

            candidateRequestIds.Add(candidate.Entry.RequestId);
            prunedCandidates.Add(candidate);
        }

        if (prunedCandidates.Count == 0)
        {
            return [];
        }

        var receiptsByRequestId = new Dictionary<Guid, MutationReceipt>(candidateRequestIds.Count);

        foreach (var batch in candidateRequestIds.Chunk(MerchantHintReceiptBatchSize))
        {
            var receipts = await _ledgerRepository.GetMutationReceiptsAsync(
                ledgerId,
                QuickEntryCreateOperation,
                batch,
                cancellationToken);

            foreach (var receipt in receipts)
            {
                receiptsByRequestId[receipt.RequestId] = receipt;
            }
        }

        var grouped = new Dictionary<(LedgerEntryKind Kind, string Merchant, string Category), int>();

        foreach (var (entry, merchant) in prunedCandidates)
        {
            if (!receiptsByRequestId.TryGetValue(entry.RequestId, out var receipt)
                || !TryGetVerifiedQuickEntryReceipt(receipt, ledgerId, out var originalEntry)
                || originalEntry is null)
            {
                continue;
            }

            // 必须同时核验 EntryId、来源、状态、收支方向、金额、业务日期与完整原始备注未经改写，缺证据一律不外发。
            if (originalEntry.Id != entry.Id
                || originalEntry.Kind != entry.Kind
                || originalEntry.Amount != entry.Amount
                || originalEntry.BusinessDate != entry.BusinessDate
                || !HasQuickEntryNotePrefix(originalEntry.Note)
                || !string.Equals(originalEntry.Note, entry.Note, StringComparison.Ordinal)
                || !string.Equals(QuickEntrySanitizer.ExtractMerchantHint(originalEntry.Note), merchant, StringComparison.Ordinal))
            {
                continue;
            }

            var key = (entry.Kind, merchant, entry.Category);
            grouped[key] = grouped.GetValueOrDefault(key) + 1;
        }

        return grouped
            .Where(item => item.Value >= MinimumMerchantHintCount)
            .OrderByDescending(item => item.Value)
            .ThenBy(item => item.Key.Merchant, StringComparer.Ordinal)
            .ThenBy(item => item.Key.Category, StringComparer.Ordinal)
            .Take(MaxMerchantHints)
            .Select(item => new QuickEntryMerchantHint(
                item.Key.Merchant,
                item.Key.Kind,
                item.Key.Category,
                item.Value))
            .ToList();
    }

    private static bool HasQuickEntryNotePrefix(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return false;
        }

        return note.StartsWith($"{ApplePayNotePrefix} · ", StringComparison.Ordinal)
            || note.StartsWith($"{OcrNotePrefix} · ", StringComparison.Ordinal);
    }

    private static QuickEntryWriteResponse MapWriteResponse(
        string status,
        string prefix,
        LedgerEntryDto entry,
        string safeNote,
        bool isReplay)
    {
        var kindLabel = entry.Kind == LedgerEntryKind.Income ? "收入" : "支出";
        var message = $"{prefix}：{kindLabel} ¥{entry.Amount:0.00} · {entry.Category}（{entry.BusinessDate:yyyy-MM-dd}）";

        return new QuickEntryWriteResponse(
            status,
            message,
            entry.Id,
            entry.Kind,
            entry.Category,
            entry.Amount,
            entry.BusinessDate,
            safeNote,
            isReplay);
    }

    private static IntentDecision EvaluateIntent(string? rawIntent, string? rawReason)
    {
        var normalized = rawIntent?.Trim().ToLowerInvariant() ?? "unknown";
        var safeReason = SanitizeReason(rawReason);

        return normalized switch
        {
            "expense" => new IntentDecision(QuickEntryStatusCodes.Ready, LedgerEntryKind.Expense, string.Empty),
            "income" => new IntentDecision(QuickEntryStatusCodes.Ready, LedgerEntryKind.Income, string.Empty),
            "internal_transfer" => new IntentDecision(
                QuickEntryStatusCodes.Blocked,
                null,
                string.IsNullOrWhiteSpace(safeReason) ? "判定为内部划转，已拦截未入账。" : $"判定为内部划转：{safeReason}"),
            "investment" => new IntentDecision(
                QuickEntryStatusCodes.Blocked,
                null,
                string.IsNullOrWhiteSpace(safeReason) ? "判定为投资交易，已拦截未入账。" : $"判定为投资交易：{safeReason}"),
            "non_consumption" => new IntentDecision(
                QuickEntryStatusCodes.Blocked,
                null,
                string.IsNullOrWhiteSpace(safeReason) ? "判定为非消费记录，已拦截未入账。" : $"判定为非消费记录：{safeReason}"),
            _ => new IntentDecision(
                QuickEntryStatusCodes.Skipped,
                null,
                string.IsNullOrWhiteSpace(safeReason) ? "未能确认收支类型，已跳过。" : $"已跳过：{safeReason}")
        };
    }

    private static string SanitizeReason(string? rawReason)
    {
        if (string.IsNullOrWhiteSpace(rawReason))
        {
            return string.Empty;
        }

        var redacted = QuickEntrySanitizer.Redact(rawReason)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

        return QuickEntrySanitizer.Truncate(redacted, MaxReasonLength);
    }

    private static string? MatchCategoryName(string? rawCategory, IReadOnlyList<string> availableCategories)
    {
        if (string.IsNullOrWhiteSpace(rawCategory))
        {
            return null;
        }

        var normalized = rawCategory.Trim();
        return availableCategories.FirstOrDefault(name => string.Equals(name, normalized, StringComparison.Ordinal));
    }

    private static string BuildNote(string prefix, string merchant)
    {
        var candidate = $"{prefix} · {merchant}".Trim();
        return QuickEntrySanitizer.Truncate(candidate, LedgerEntry.MaximumNoteLength);
    }

    private static bool IsValidAmount(decimal amount)
    {
        return amount > 0m
            && amount <= LedgerEntry.MaximumAmount
            && decimal.Round(amount, 2) == amount;
    }

    private sealed record IntentDecision(string Status, LedgerEntryKind? Kind, string Message);

    private sealed record QuickEntryApplePayIdentity(
        string EntryType,
        Guid LedgerId,
        Guid RequestId,
        string Amount,
        DateOnly BusinessDate,
        string RawMerchant);
}
