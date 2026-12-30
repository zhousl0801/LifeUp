using System.Security.Cryptography;
using System.Text;
using LifeUp.Application.Ingest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;

namespace LifeUp.Api.Controllers;

/// <summary>
/// 供 iPhone 快捷指令调用的自动记账入口。
/// 默认关闭，使用独立请求头 <c>X-Ingest-Token</c> 固定时间校验并施加内存限流。
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/ingest/quick-entry")]
public sealed class IngestController : ControllerBase
{
    /// <summary>承载独立快捷指令令牌的请求头。</summary>
    public const string TokenHeader = "X-Ingest-Token";

    private static readonly QuickEntryTemplateDescriptor[] s_templates =
    [
        new(
            "screenshot",
            "敲背面截屏即时记",
            "截屏后本地 OCR（不存相册），预览确认、改分类或取消后再提交。",
            "lifeup-screenshot-quick-entry.unsigned.shortcut",
            "/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut",
            "lifeup-screenshot-quick-entry.shortcut",
            "/shortcuts/lifeup-screenshot-quick-entry.shortcut"),
        new(
            "apple-pay",
            "Apple Pay 自动直记",
            "由「交易」自动化传入金额与商户（可选 requestId / transactionId），缺失跳过，结果直接弹窗展示。",
            "lifeup-apple-pay-quick-entry.unsigned.shortcut",
            "/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut",
            "lifeup-apple-pay-quick-entry.shortcut",
            "/shortcuts/lifeup-apple-pay-quick-entry.shortcut")
    ];

    private readonly QuickEntryService _quickEntryService;
    private readonly QuickEntryRateLimiter _rateLimiter;
    private readonly IOptionsMonitor<QuickEntryOptions> _optionsMonitor;
    private readonly IWebHostEnvironment _environment;

    public IngestController(
        QuickEntryService quickEntryService,
        QuickEntryRateLimiter rateLimiter,
        IOptionsMonitor<QuickEntryOptions> optionsMonitor,
        IWebHostEnvironment environment)
    {
        _quickEntryService = quickEntryService;
        _rateLimiter = rateLimiter;
        _optionsMonitor = optionsMonitor;
        _environment = environment;
    }

    /// <summary>
    /// 查询快捷指令自动记账的服务端就绪状态与静态模板可用性；绝不返回密钥或内部地址。
    /// </summary>
    [HttpGet("status")]
    [ProducesResponseType<QuickEntryStatusDto>(StatusCodes.Status200OK)]
    public IActionResult GetStatus()
    {
        var options = _optionsMonitor.CurrentValue;
        var tokenConfigured = !string.IsNullOrWhiteSpace(options.IngestToken);
        var previewSigningKeyConfigured = options.IsPreviewSigningKeyValid;
        var modelConfigured = !string.IsNullOrWhiteSpace(options.ModelApiKey)
            && !string.IsNullOrWhiteSpace(options.ModelBaseUrl)
            && !string.IsNullOrWhiteSpace(options.ModelName);
        var isReady = options.Enabled && tokenConfigured && previewSigningKeyConfigured && modelConfigured;

        var missing = new List<string>();

        if (!options.Enabled)
        {
            missing.Add("QuickEntry__Enabled=true");
        }

        if (!tokenConfigured)
        {
            missing.Add("QuickEntry__IngestToken");
        }

        if (!previewSigningKeyConfigured)
        {
            missing.Add(options.IsPreviewSigningKeySameAsIngestToken
                ? "QuickEntry__PreviewSigningKey（不能与 QuickEntry__IngestToken 相同）"
                : "QuickEntry__PreviewSigningKey");
        }

        if (!modelConfigured)
        {
            missing.Add("QuickEntry__ModelApiKey");
        }

        var message = isReady
            ? "快捷指令自动记账已就绪，可通过独立令牌调用。"
            : $"快捷指令自动记账未就绪，请在服务端配置：{string.Join("、", missing)}。";

        var templates = s_templates
            .Select(BuildTemplateStatus)
            .ToList();

        return Ok(new QuickEntryStatusDto(
            options.Enabled,
            tokenConfigured,
            previewSigningKeyConfigured,
            modelConfigured,
            isReady,
            message,
            options.MaxTextLength,
            options.MaxRequestsPerMinute,
            options.MaxRequestsPerDay,
            templates));
    }

    /// <summary>
    /// OCR 文本预解析：脱敏后调用模型返回候选与签名预览令牌，不写入账本。
    /// </summary>
    [HttpPost("parse")]
    [ProducesResponseType<QuickEntryParseResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Parse(
        [FromBody] QuickEntryParseRequest? request,
        CancellationToken cancellationToken)
    {
        var guardFailure = EnsureAuthorizedAndWithinLimit();

        if (guardFailure is not null)
        {
            return guardFailure;
        }

        var outcome = await _quickEntryService.ParseOcrAsync(request, cancellationToken);
        return ToActionResult(outcome);
    }

    /// <summary>
    /// 确认预览并写入账本（仅允许修改为同方向的启用二级分类，金额与日期由预览令牌绑定）。
    /// </summary>
    [HttpPost("commit")]
    [ProducesResponseType<QuickEntryWriteResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<QuickEntryWriteResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Commit(
        [FromBody] QuickEntryCommitRequest? request,
        CancellationToken cancellationToken)
    {
        var guardFailure = EnsureAuthorizedAndWithinLimit();

        if (guardFailure is not null)
        {
            return guardFailure;
        }

        var outcome = await _quickEntryService.CommitPreviewAsync(request, cancellationToken);
        return ToActionResult(outcome);
    }

    /// <summary>
    /// Apple Pay 一步自动入账：金额以系统传入值为准，缺失跳过，命中防重或非消费规则不写入。
    /// </summary>
    [HttpPost]
    [ProducesResponseType<QuickEntryWriteResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<QuickEntryWriteResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> RecordApplePay(
        [FromBody] QuickEntryApplePayRequest? request,
        CancellationToken cancellationToken)
    {
        var guardFailure = EnsureAuthorizedAndWithinLimit();

        if (guardFailure is not null)
        {
            return guardFailure;
        }

        var outcome = await _quickEntryService.RecordApplePayAsync(request, cancellationToken);
        return ToActionResult(outcome);
    }

    private IActionResult? EnsureAuthorizedAndWithinLimit()
    {
        var options = _optionsMonitor.CurrentValue;

        if (!options.IsReady)
        {
            return CreateProblemResult(
                StatusCodes.Status503ServiceUnavailable,
                "服务未启用",
                "快捷指令自动记账尚未启用或未完成服务端配置（QuickEntry__Enabled / QuickEntry__IngestToken / 独立 QuickEntry__PreviewSigningKey / QuickEntry__ModelApiKey）。");
        }

        var providedToken = Request.Headers[TokenHeader].ToString();

        if (!TokenMatches(options.IngestToken, providedToken))
        {
            return CreateProblemResult(
                StatusCodes.Status401Unauthorized,
                "鉴权失败",
                "快捷指令调用令牌无效。");
        }

        var rateLimit = _rateLimiter.TryAcquire();

        if (!rateLimit.IsAllowed)
        {
            Response.Headers.RetryAfter = rateLimit.RetryAfterSeconds.ToString();
            return CreateProblemResult(
                StatusCodes.Status429TooManyRequests,
                "请求过于频繁",
                rateLimit.Reason ?? "调用过于频繁，请稍后再试。");
        }

        return null;
    }

    private QuickEntryTemplateStatusDto BuildTemplateStatus(QuickEntryTemplateDescriptor template)
    {
        var signedAvailable = IsTemplateAvailable(template.SignedFileName);
        var unsignedAvailable = IsTemplateAvailable(template.UnsignedFileName);
        var fileName = signedAvailable
            ? template.SignedFileName
            : unsignedAvailable
                ? template.UnsignedFileName
                : template.SignedFileName;
        var downloadUrl = signedAvailable
            ? template.SignedDownloadUrl
            : unsignedAvailable
                ? template.UnsignedDownloadUrl
                : template.SignedDownloadUrl;

        return new QuickEntryTemplateStatusDto(
            template.Id,
            template.Title,
            template.Description,
            fileName,
            downloadUrl,
            signedAvailable || unsignedAvailable,
            signedAvailable,
            template.SignedFileName,
            template.UnsignedFileName,
            unsignedAvailable,
            unsignedAvailable ? template.UnsignedDownloadUrl : null);
    }

    private bool IsTemplateAvailable(string fileName)
    {
        // 与 UseStaticFiles 共享同一 FileProvider，避免从仓库根目录启动或使用静态资产清单时误判为不可用。
        var file = _environment.WebRootFileProvider.GetFileInfo($"shortcuts/{fileName}");
        return file.Exists && !file.IsDirectory && file.Length > 0;
    }

    private IActionResult ToActionResult<T>(QuickEntryOutcome<T> outcome)
    {
        return outcome.Outcome switch
        {
            QuickEntryOutcomeKind.Ok => Ok(outcome.Data),
            QuickEntryOutcomeKind.Created => StatusCode(StatusCodes.Status201Created, outcome.Data),
            QuickEntryOutcomeKind.Invalid => CreateValidationProblemResult(outcome.Errors),
            QuickEntryOutcomeKind.Conflict => CreateProblemResult(
                StatusCodes.Status409Conflict,
                "操作冲突",
                outcome.Errors.FirstOrDefault() ?? "请求与当前预览或账本状态冲突。"),
            QuickEntryOutcomeKind.NotFound => CreateProblemResult(
                StatusCodes.Status404NotFound,
                "账本尚未初始化",
                outcome.Errors.FirstOrDefault() ?? "请先设置账本起始日期和现金余额。"),
            QuickEntryOutcomeKind.UpstreamError => CreateProblemResult(
                StatusCodes.Status502BadGateway,
                "智能识别服务暂不可用",
                outcome.Errors.FirstOrDefault() ?? "模型服务暂时不可用，请稍后重试。"),
            _ => throw new InvalidOperationException("未知的快捷指令结果。")
        };
    }

    private ObjectResult CreateProblemResult(int statusCode, string title, string detail)
    {
        var problem = new ProblemDetails
        {
            Title = title,
            Detail = detail,
            Status = statusCode
        };
        problem.Extensions["message"] = detail;
        return StatusCode(statusCode, problem);
    }

    private BadRequestObjectResult CreateValidationProblemResult(IReadOnlyList<string> errors)
    {
        var modelState = BuildModelState(errors);
        var detail = errors.Count > 0 ? string.Join(" ", errors) : "请求参数无效。";
        var problem = new ValidationProblemDetails(modelState)
        {
            Title = "参数校验失败",
            Detail = detail,
            Status = StatusCodes.Status400BadRequest
        };
        problem.Extensions["message"] = detail;
        return BadRequest(problem);
    }

    private static bool TokenMatches(string expected, string provided)
    {
        if (string.IsNullOrEmpty(provided))
        {
            return false;
        }

        // 先做定长摘要再固定时间比较，避免长度和字节位置信息泄漏。
        var expectedDigest = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var providedDigest = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(expectedDigest, providedDigest);
    }

    private static ModelStateDictionary BuildModelState(IReadOnlyList<string> errors)
    {
        var modelState = new ModelStateDictionary();

        foreach (var error in errors)
        {
            modelState.AddModelError(string.Empty, error);
        }

        return modelState;
    }

    private sealed record QuickEntryTemplateDescriptor(
        string Id,
        string Title,
        string Description,
        string UnsignedFileName,
        string UnsignedDownloadUrl,
        string SignedFileName,
        string SignedDownloadUrl);

    /// <summary>快捷指令模板下载项状态（优先提供已签名版，缺失时降级未签名模板）。</summary>
    public sealed record QuickEntryTemplateStatusDto(
        string Id,
        string Title,
        string Description,
        string FileName,
        string DownloadUrl,
        bool Available,
        bool Signed,
        string SignedFileName,
        string UnsignedFileName,
        bool UnsignedAvailable,
        string? UnsignedDownloadUrl);

    /// <summary>快捷指令配置状态响应（不含任何密钥、令牌或模型地址）。</summary>
    public sealed record QuickEntryStatusDto(
        bool Enabled,
        bool TokenConfigured,
        bool PreviewSigningKeyConfigured,
        bool ModelConfigured,
        bool IsReady,
        string Message,
        int MaxTextLength,
        int MaxRequestsPerMinute,
        int MaxRequestsPerDay,
        IReadOnlyList<QuickEntryTemplateStatusDto> Templates);
}
