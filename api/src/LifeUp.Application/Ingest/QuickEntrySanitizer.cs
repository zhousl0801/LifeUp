using System.Text.RegularExpressions;

namespace LifeUp.Application.Ingest;

/// <summary>
/// 快捷指令输入脱敏与意图初筛工具。
/// 所有 OCR 文本、商户名与历史参考在离开应用层前都必须经过此类清洗。
/// </summary>
public static partial class QuickEntrySanitizer
{
    /// <summary>识别不出商户名时使用的占位文案（不作为历史商户参考外发）。</summary>
    public const string UnknownMerchant = "未识别商户";

    private const int MaximumMerchantLength = 40;
    private const int MaximumHintMerchantLength = 16;

    private static readonly string[] s_knownNotePrefixes =
    [
        "Apple Pay · ",
        "截图记账 · ",
        "快捷记账 · "
    ];

    private static readonly string[] s_blockedKeywords =
    [
        "基金申购",
        "基金赎回",
        "买入基金",
        "卖出基金",
        "基金转换",
        "定投扣款",
        "股票买入",
        "股票卖出",
        "买入股票",
        "卖出股票",
        "银证转账",
        "证券转银行",
        "银行转证券",
        "积存金买入",
        "积存金卖出",
        "买入黄金",
        "卖出黄金",
        "余额宝转入",
        "余额宝转出",
        "零钱提现",
        "提现至银行卡",
        "提现到银行卡",
        "账户互转",
        "本人转账",
        "银行卡互转",
        "内部转账",
        "信用卡还款",
        "花呗还款",
        "白条还款",
        "还信用卡",
        "交易关闭",
        "订单已取消",
        "已取消订单",
        "支付失败",
        "付款失败",
        "待支付",
        "待付款"
    ];

    /// <summary>
    /// 清洗控制字符并对证件号、卡号、手机号、邮箱、单号、验证码及账户余额脱敏。
    /// </summary>
    public static string Redact(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var cleaned = ControlCharsRegex().Replace(input, string.Empty).Trim();

        cleaned = IdCardRegex().Replace(cleaned, "[证件号]");
        cleaned = EmailRegex().Replace(cleaned, "[邮箱]");
        cleaned = OrderIdRegex().Replace(cleaned, "${label}[单号]");
        cleaned = VerificationCodeRegex().Replace(cleaned, "${label}[已脱敏]");
        cleaned = BalanceLineRegex().Replace(cleaned, "${label}[余额已脱敏]");
        cleaned = CardTailRegex().Replace(cleaned, "尾号[已脱敏]");
        cleaned = SpacedCardNumberRegex().Replace(cleaned, "[卡号]");
        cleaned = MobilePhoneRegex().Replace(cleaned, "[手机号]");
        cleaned = LongDigitsRegex().Replace(cleaned, "[编号]");
        cleaned = HorizontalWhitespaceRegex().Replace(cleaned, " ");
        cleaned = ExcessiveNewlinesRegex().Replace(cleaned, "\n\n");

        return cleaned.Trim();
    }

    /// <summary>
    /// 清洗商户名称，去除换行、控制字符与敏感片段但不截断长度；
    /// 用于拦截规则检查等需要覆盖完整商户文本的场景。
    /// </summary>
    public static string NormalizeMerchant(string? rawMerchant)
    {
        if (string.IsNullOrWhiteSpace(rawMerchant))
        {
            return string.Empty;
        }

        var redacted = Redact(rawMerchant)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

        return HorizontalWhitespaceRegex().Replace(redacted, " ").Trim();
    }

    /// <summary>
    /// 清洗商户名称，去除换行、控制字符与敏感片段并限制展示长度。
    /// </summary>
    public static string SanitizeMerchant(string? rawMerchant)
    {
        var normalized = NormalizeMerchant(rawMerchant);
        return TruncateMerchant(normalized);
    }

    internal static string TruncateMerchant(string normalizedMerchant)
    {
        return Truncate(normalizedMerchant, MaximumMerchantLength);
    }

    /// <summary>
    /// 按 UTF-16 长度上限安全截断文本，避免切断合法的 Unicode 代理对。
    /// </summary>
    internal static string Truncate(string value, int maximumLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumLength);

        if (value.Length <= maximumLength)
        {
            return value;
        }

        var end = maximumLength;

        if (char.IsSurrogatePair(value, end - 1))
        {
            end--;
        }

        return value[..end].Trim();
    }

    /// <summary>
    /// 仅从带已知快捷记账结构化前缀的历史备注中提取可安全外发给模型的短商户名；
    /// 拒绝自由备注、占位商户、金额/日期/数字/敏感脱敏占位符及拦截关键词。
    /// </summary>
    public static string? ExtractMerchantHint(string? rawNote)
    {
        if (string.IsNullOrWhiteSpace(rawNote))
        {
            return null;
        }

        var trimmed = rawNote.Trim();
        var isStructuredPrefix = false;

        foreach (var prefix in s_knownNotePrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.Ordinal))
            {
                trimmed = trimmed[prefix.Length..].Trim();
                isStructuredPrefix = true;
                break;
            }
        }

        if (!isStructuredPrefix)
        {
            return null;
        }

        var separatorIndex = trimmed.IndexOf(" · ", StringComparison.Ordinal);

        if (separatorIndex > 0)
        {
            trimmed = trimmed[..separatorIndex].Trim();
        }

        var candidate = SanitizeMerchant(trimmed);

        if (candidate.Length < 2 || candidate.Length > MaximumHintMerchantLength)
        {
            return null;
        }

        if (string.Equals(candidate, UnknownMerchant, StringComparison.Ordinal))
        {
            return null;
        }

        if (candidate.Contains('[', StringComparison.Ordinal) || candidate.Contains(']', StringComparison.Ordinal))
        {
            return null;
        }

        if (HintDisallowedCharsRegex().IsMatch(candidate))
        {
            return null;
        }

        if (DetectBlockedReason(candidate) is not null)
        {
            return null;
        }

        return candidate;
    }

    /// <summary>
    /// 检测文本是否明确命中内部划转、投资或非消费关键词。
    /// </summary>
    public static string? DetectBlockedReason(string sanitizedText)
    {
        if (string.IsNullOrWhiteSpace(sanitizedText))
        {
            return null;
        }

        foreach (var keyword in s_blockedKeywords)
        {
            if (sanitizedText.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return $"检测到「{keyword}」，属于内部划转、投资或非消费记录，已拦截未入账。";
            }
        }

        return null;
    }

    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]")]
    private static partial Regex ControlCharsRegex();

    [GeneratedRegex(@"(?<!\d)[1-9]\d{5}(?:18|19|20)\d{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01])\d{3}[\dXx](?![\dXx])")]
    private static partial Regex IdCardRegex();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<label>(?:商户单号|交易单号|订单编号|订单号|流水号|参考号|授权码)[:：\s]*)[A-Za-z0-9\-_]{8,}", RegexOptions.IgnoreCase)]
    private static partial Regex OrderIdRegex();

    [GeneratedRegex(@"(?<label>(?:验证码|动态码|校验码|交易密码|登录密码|密码|CVV2?|CVC)[:：\s]*)[A-Za-z0-9]{3,12}", RegexOptions.IgnoreCase)]
    private static partial Regex VerificationCodeRegex();

    [GeneratedRegex(@"(?<label>(?:账户余额|可用余额|当前余额|银行卡余额|可用额度|剩余额度|(?<!实付|应付)余额)[:：\s]*)[¥￥$]?\s*[\d,]+(?:\.\d{1,2})?", RegexOptions.IgnoreCase)]
    private static partial Regex BalanceLineRegex();

    [GeneratedRegex(@"(?:尾号|卡号尾号)[:：\s]*\d{3,6}")]
    private static partial Regex CardTailRegex();

    [GeneratedRegex(@"(?<!\d)(?:\d{4}[\s\-]){2,4}\d{1,6}(?!\d)")]
    private static partial Regex SpacedCardNumberRegex();

    [GeneratedRegex(@"(?<!\d)(?:\+?86[\s\-]?)?1[3-9]\d[\s\-]?\d{4}[\s\-]?\d{4}(?!\d)")]
    private static partial Regex MobilePhoneRegex();

    [GeneratedRegex(@"(?<!\d)\d{11,}(?!\d)")]
    private static partial Regex LongDigitsRegex();

    [GeneratedRegex(@"[^\S\r\n]+")]
    private static partial Regex HorizontalWhitespaceRegex();

    [GeneratedRegex(@"(?:\r?\n){3,}")]
    private static partial Regex ExcessiveNewlinesRegex();

    [GeneratedRegex(@"[0-9¥￥$€£元块，。！？；：,.!?;:(){}<>""'\\/@#%^&*=+]")]
    private static partial Regex HintDisallowedCharsRegex();
}
