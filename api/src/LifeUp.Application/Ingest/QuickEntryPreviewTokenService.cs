using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Ingest;

/// <summary>预览令牌中绑定的不可篡改记账快照。</summary>
public sealed record QuickEntryPreviewPayload(
    Guid LedgerId,
    Guid RequestId,
    LedgerEntryKind Kind,
    decimal Amount,
    DateOnly BusinessDate,
    string Merchant,
    string Note,
    string SuggestedCategory,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    string Nonce);

/// <summary>
/// 预览与确认绑定的 HMAC-SHA256 令牌工具，避免确认请求篡改金额、日期或方向。
/// </summary>
public sealed class QuickEntryPreviewTokenService
{
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web);

    private readonly byte[] _signingKey;

    public QuickEntryPreviewTokenService(QuickEntryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.IsPreviewSigningKeyValid)
        {
            throw new InvalidOperationException("预览签名密钥未独立配置，或与独立令牌相同。");
        }

        // 仅使用独立服务端签名密钥派生 HMAC 密钥，绝不从客户端调用令牌派生。
        var normalizedKey = options.PreviewSigningKey.Trim();
        _signingKey = SHA256.HashData(Encoding.UTF8.GetBytes($"lifeup-quick-entry-preview-v2:{normalizedKey}"));
    }

    /// <summary>签发预览令牌。</summary>
    public string Issue(QuickEntryPreviewPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload, s_jsonOptions);
        var signature = ComputeSignature(jsonBytes);

        return $"{Base64UrlEncode(jsonBytes)}.{Base64UrlEncode(signature)}";
    }

    /// <summary>验签并解码预览令牌，检查签名和有效期。</summary>
    public bool TryValidate(
        string? token,
        Guid expectedLedgerId,
        DateTimeOffset now,
        out QuickEntryPreviewPayload? payload,
        out string error)
    {
        payload = null;

        if (string.IsNullOrWhiteSpace(token))
        {
            error = "预览令牌为空，请重新识别。";
            return false;
        }

        var parts = token.Split('.');

        if (parts.Length != 2)
        {
            error = "预览令牌格式无效，请重新识别。";
            return false;
        }

        byte[] payloadBytes;
        byte[] providedSignature;

        try
        {
            payloadBytes = Base64UrlDecode(parts[0]);
            providedSignature = Base64UrlDecode(parts[1]);
        }
        catch (FormatException)
        {
            error = "预览令牌编码无效，请重新识别。";
            return false;
        }

        var expectedSignature = ComputeSignature(payloadBytes);

        if (!CryptographicOperations.FixedTimeEquals(expectedSignature, providedSignature))
        {
            error = "预览令牌校验失败，内容可能已被修改。";
            return false;
        }

        QuickEntryPreviewPayload? decoded;

        try
        {
            decoded = JsonSerializer.Deserialize<QuickEntryPreviewPayload>(payloadBytes, s_jsonOptions);
        }
        catch (JsonException)
        {
            error = "预览令牌内容无效，请重新识别。";
            return false;
        }

        if (decoded is null
            || decoded.LedgerId == Guid.Empty
            || decoded.RequestId == Guid.Empty
            || string.IsNullOrWhiteSpace(decoded.Nonce))
        {
            error = "预览令牌内容不完整，请重新识别。";
            return false;
        }

        if (decoded.LedgerId != expectedLedgerId)
        {
            error = "预览令牌与当前账本不匹配，请重新识别。";
            return false;
        }

        if (now > decoded.ExpiresAt)
        {
            error = "预览已过期，请重新截屏识别。";
            return false;
        }

        payload = decoded;
        error = string.Empty;
        return true;
    }

    private byte[] ComputeSignature(byte[] payloadBytes)
    {
        return HMACSHA256.HashData(_signingKey, payloadBytes);
    }

    private static string Base64UrlEncode(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value
            .Replace('-', '+')
            .Replace('_', '/');

        var remainder = padded.Length % 4;

        if (remainder == 2)
        {
            padded += "==";
        }
        else if (remainder == 3)
        {
            padded += "=";
        }
        else if (remainder != 0)
        {
            throw new FormatException("Base64Url 长度无效。");
        }

        return Convert.FromBase64String(padded);
    }
}
