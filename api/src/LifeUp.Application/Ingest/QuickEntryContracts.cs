using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Ingest;

/// <summary>模型调用模式。</summary>
public enum QuickEntryMode
{
    OcrPreview,
    ApplePay
}

/// <summary>快捷指令接口返回的状态编码。</summary>
public static class QuickEntryStatusCodes
{
    /// <summary>OCR 解析成功，已签发预览令牌等待确认。</summary>
    public const string Ready = "ready";

    /// <summary>已成功写入账本。</summary>
    public const string Recorded = "recorded";

    /// <summary>命中相同 RequestId，按幂等结果返回原记录。</summary>
    public const string Replayed = "replayed";

    /// <summary>信息缺失或无法识别，已跳过写入。</summary>
    public const string Skipped = "skipped";

    /// <summary>判定为内部划转、投资或非消费记录，已拦截写入。</summary>
    public const string Blocked = "blocked";

    /// <summary>命中 5 分钟同日同金额防重窗口，未重复写入。</summary>
    public const string Duplicate = "duplicate";
}

/// <summary>传给模型的当前启用二级分类选项。</summary>
public sealed record QuickEntryCategoryOption(
    LedgerEntryKind Kind,
    string Name,
    string? GroupName);

/// <summary>传给模型的近 90 天高频商户分类参考（不含金额、日期与原始备注）。</summary>
public sealed record QuickEntryMerchantHint(
    string Merchant,
    LedgerEntryKind Kind,
    string Category,
    int Count);

/// <summary>模型解析输入（仅含必要脱敏信息）。</summary>
public sealed record QuickEntryModelInput(
    QuickEntryMode Mode,
    string SanitizedText,
    decimal? FixedAmount,
    DateOnly Today,
    IReadOnlyList<QuickEntryCategoryOption> Categories,
    IReadOnlyList<QuickEntryMerchantHint> MerchantHints);

/// <summary>模型输出的结构化候选，无任何写入权限。</summary>
public sealed record QuickEntryModelCandidate(
    string Intent,
    decimal? Amount,
    DateOnly? BusinessDate,
    string? Category,
    string? Merchant,
    decimal? Confidence,
    string? Reason);

/// <summary>OCR 预览请求。</summary>
public sealed record QuickEntryParseRequest(string? OcrText);

/// <summary>预览确认写入请求。</summary>
public sealed record QuickEntryCommitRequest(
    string? PreviewToken,
    Guid RequestId,
    string? Category = null,
    LedgerEntryKind? ExpectedKind = null,
    decimal? ExpectedAmount = null,
    DateOnly? ExpectedBusinessDate = null);

/// <summary>Apple Pay 一步自动入账请求。</summary>
public sealed record QuickEntryApplePayRequest(
    [property: JsonConverter(typeof(FlexibleNullableDecimalJsonConverter))] decimal? Amount,
    string? Merchant,
    string? RequestId = null,
    DateOnly? BusinessDate = null,
    string? TransactionId = null);

/// <summary>
/// 兼容快捷指令字典在缺失金额时传入空字符串，以及以受控人民币格式字符串传入金额。
/// 严格拒绝歧义千分位/小数逗号（如 <c>12,50</c>）、非人民币币种、科学计数法与超过两位小数。
/// </summary>
public sealed partial class FlexibleNullableDecimalJsonConverter : JsonConverter<decimal?>
{
    public override decimal? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType == JsonTokenType.Number)
        {
            if (ContainsExponent(ref reader) || !reader.TryGetDecimal(out var numericValue))
            {
                throw new JsonException("金额格式无效。");
            }

            if (numericValue.Scale > 2)
            {
                throw new JsonException("金额最多保留两位小数。");
            }

            return numericValue;
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            var raw = reader.GetString()?.Trim();

            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            var match = StrictCnyAmountRegex().Match(raw);

            if (!match.Success)
            {
                throw new JsonException("金额格式无效或币种不受支持，仅接受最多两位小数的人民币金额。");
            }

            if (match.Groups["prefix"].Success && match.Groups["suffix"].Success)
            {
                throw new JsonException("金额币种标识重复，请仅保留一处。");
            }

            var normalized = match.Groups["number"].Value.Replace(",", string.Empty, StringComparison.Ordinal);

            if (decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
                && parsed.Scale <= 2)
            {
                return parsed;
            }

            throw new JsonException("金额格式无效。");
        }

        throw new JsonException("金额格式无效。");
    }

    public override void Write(Utf8JsonWriter writer, decimal? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteNumberValue(value.Value);
    }

    private static bool ContainsExponent(ref Utf8JsonReader reader)
    {
        if (!reader.HasValueSequence)
        {
            return reader.ValueSpan.IndexOfAny((byte)'e', (byte)'E') >= 0;
        }

        foreach (var segment in reader.ValueSequence)
        {
            if (segment.Span.IndexOfAny((byte)'e', (byte)'E') >= 0)
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(
        @"^(?:(?<prefix>¥|￥|CNY|RMB)[\s\u00A0]*)?(?<number>(?:\d+|[1-9]\d{0,2}(?:,\d{3})+)(?:\.\d{1,2})?)(?:[\s\u00A0]*(?<suffix>CNY|RMB|元))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StrictCnyAmountRegex();
}

/// <summary>OCR 预览候选信息。</summary>
public sealed record QuickEntryCandidateDto(
    LedgerEntryKind Kind,
    decimal Amount,
    DateOnly BusinessDate,
    string Category,
    string Merchant,
    string Note,
    decimal? Confidence);

/// <summary>重复风险提示信息。</summary>
public sealed record QuickEntryDuplicateDto(
    Guid ExistingEntryId,
    string Category,
    DateTimeOffset CreatedAt);

/// <summary>OCR 预览响应。</summary>
public sealed record QuickEntryParseResponse(
    string Status,
    string Message,
    string? PreviewToken = null,
    DateTimeOffset? ExpiresAt = null,
    QuickEntryCandidateDto? Candidate = null,
    IReadOnlyList<string>? Categories = null,
    QuickEntryDuplicateDto? Duplicate = null,
    Guid? RequestId = null);

/// <summary>确认入账或 Apple Pay 一步入账响应（不暴露现金余额或既有私人备注）。</summary>
public sealed record QuickEntryWriteResponse(
    string Status,
    string Message,
    Guid? EntryId = null,
    LedgerEntryKind? Kind = null,
    string? Category = null,
    decimal? Amount = null,
    DateOnly? BusinessDate = null,
    string? Note = null,
    bool IsIdempotentReplay = false,
    QuickEntryDuplicateDto? Duplicate = null);

/// <summary>服务层操作结果分类。</summary>
public enum QuickEntryOutcomeKind
{
    Ok,
    Created,
    Invalid,
    Conflict,
    NotFound,
    UpstreamError
}

/// <summary>通用快捷指令服务结果。</summary>
public sealed record QuickEntryOutcome<T>(
    QuickEntryOutcomeKind Outcome,
    T? Data,
    IReadOnlyList<string> Errors)
{
    public static QuickEntryOutcome<T> Ok(T data)
    {
        return new QuickEntryOutcome<T>(QuickEntryOutcomeKind.Ok, data, []);
    }

    public static QuickEntryOutcome<T> Created(T data)
    {
        return new QuickEntryOutcome<T>(QuickEntryOutcomeKind.Created, data, []);
    }

    public static QuickEntryOutcome<T> Invalid(string error)
    {
        return new QuickEntryOutcome<T>(QuickEntryOutcomeKind.Invalid, default, [error]);
    }

    public static QuickEntryOutcome<T> Conflict(string error)
    {
        return new QuickEntryOutcome<T>(QuickEntryOutcomeKind.Conflict, default, [error]);
    }

    public static QuickEntryOutcome<T> NotFound(string error)
    {
        return new QuickEntryOutcome<T>(QuickEntryOutcomeKind.NotFound, default, [error]);
    }

    public static QuickEntryOutcome<T> UpstreamError(string error)
    {
        return new QuickEntryOutcome<T>(QuickEntryOutcomeKind.UpstreamError, default, [error]);
    }
}

/// <summary>模型解析客户端契约。</summary>
public interface IQuickEntryModelClient
{
    Task<QuickEntryModelCandidate> ParseAsync(QuickEntryModelInput input, CancellationToken cancellationToken);
}

/// <summary>模型服务调用失败异常（不携带敏感文本或密钥）。</summary>
public sealed class QuickEntryModelException : Exception
{
    public QuickEntryModelException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
