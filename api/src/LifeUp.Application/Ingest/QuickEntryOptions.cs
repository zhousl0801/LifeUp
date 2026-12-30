using System.Security.Cryptography;
using System.Text;

namespace LifeUp.Application.Ingest;

/// <summary>
/// 快捷指令自动记账的服务端配置选项，对应配置节 <c>QuickEntry</c>（环境变量 <c>QuickEntry__*</c>）。
/// 默认关闭，仅在显式开启并配置独立令牌、独立预览签名密钥与模型密钥后开放写入入口。
/// </summary>
public sealed class QuickEntryOptions
{
    public const string SectionName = "QuickEntry";

    /// <summary>是否启用快捷指令自动记账入口，默认关闭。</summary>
    public bool Enabled { get; set; }

    /// <summary>独立调用令牌，通过请求头 <c>X-Ingest-Token</c> 传入。</summary>
    public string IngestToken { get; set; } = string.Empty;

    /// <summary>
    /// 预览令牌 HMAC-SHA256 独立服务端签名密钥。
    /// 启用时必填且不得与 <see cref="IngestToken"/> 相同；缺失或同值时安全关闭。
    /// </summary>
    public string PreviewSigningKey { get; set; } = string.Empty;

    /// <summary>OpenAI 兼容接口的基础地址，默认 DeepSeek 官方地址。</summary>
    public string ModelBaseUrl { get; set; } = "https://api.deepseek.com";

    /// <summary>模型服务密钥，仅保存在服务端，绝不回显或写入日志。</summary>
    public string ModelApiKey { get; set; } = string.Empty;

    /// <summary>
    /// 使用的模型标识。2026 年 7 月旧别名 deepseek-chat / deepseek-reasoner 已下线，
    /// 默认使用 DeepSeek 当前活跃的 <c>deepseek-flash</c>，可通过配置切换（如 <c>deepseek-v4-pro</c>）。
    /// </summary>
    public string ModelName { get; set; } = "deepseek-flash";

    /// <summary>
    /// 是否显式发送 DeepSeek <c>thinking: { type: "disabled" }</c>。
    /// 为 null 时仅对 <c>api.deepseek.com</c> 自动关闭思考模式以降低延迟与成本。
    /// </summary>
    public bool? DisableThinking { get; set; }

    /// <summary>模型请求超时秒数。</summary>
    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>OCR 文本最大字符数。</summary>
    public int MaxTextLength { get; set; } = 4000;

    /// <summary>单分钟最大请求次数。</summary>
    public int MaxRequestsPerMinute { get; set; } = 10;

    /// <summary>单业务日最大请求次数。</summary>
    public int MaxRequestsPerDay { get; set; } = 100;

    /// <summary>预览令牌有效分钟数。</summary>
    public int PreviewTtlMinutes { get; set; } = 15;

    /// <summary>同日同金额防重时间窗口（分钟）。</summary>
    public int DuplicateWindowMinutes { get; set; } = 5;

    /// <summary>商户分类参考统计窗口（天）。</summary>
    public int MerchantHistoryDays { get; set; } = 90;

    /// <summary>判断预览签名密钥是否已独立配置且未与调用令牌相同。</summary>
    public bool IsPreviewSigningKeyValid =>
        !string.IsNullOrWhiteSpace(PreviewSigningKey)
        && !SecretsEqual(PreviewSigningKey, IngestToken);

    /// <summary>判断预览签名密钥是否与调用令牌相同（用于状态页给出准确提示而不回显密钥）。</summary>
    public bool IsPreviewSigningKeySameAsIngestToken =>
        SecretsEqual(PreviewSigningKey, IngestToken);

    /// <summary>判断是否具备启用所需的关键配置。</summary>
    public bool IsReady =>
        Enabled
        && !string.IsNullOrWhiteSpace(IngestToken)
        && IsPreviewSigningKeyValid
        && !string.IsNullOrWhiteSpace(ModelApiKey)
        && !string.IsNullOrWhiteSpace(ModelBaseUrl)
        && !string.IsNullOrWhiteSpace(ModelName);

    private static bool SecretsEqual(string first, string second)
    {
        var trimmedFirst = first.Trim();
        var trimmedSecond = second.Trim();

        if (trimmedFirst.Length == 0 || trimmedSecond.Length == 0)
        {
            return false;
        }

        var firstDigest = SHA256.HashData(Encoding.UTF8.GetBytes(trimmedFirst));
        var secondDigest = SHA256.HashData(Encoding.UTF8.GetBytes(trimmedSecond));
        return CryptographicOperations.FixedTimeEquals(firstDigest, secondDigest);
    }
}
