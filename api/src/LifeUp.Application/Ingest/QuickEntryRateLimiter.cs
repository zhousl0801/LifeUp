using LifeUp.Application.Ledgers;
using Microsoft.Extensions.Options;

namespace LifeUp.Application.Ingest;

/// <summary>快捷指令限流判断结果。</summary>
public sealed record QuickEntryRateLimitResult(bool IsAllowed, int RetryAfterSeconds, string? Reason);

/// <summary>
/// 内存限流器：默认限制每分钟 10 次、每个业务日 100 次。
/// 使用锁保护滑动时间窗队列，只保存时间戳，不保存任何请求内容。
/// </summary>
public sealed class QuickEntryRateLimiter
{
    private readonly Lock _lock = new();
    private readonly Queue<DateTimeOffset> _recentTimestamps = new();
    private readonly BusinessDateProvider _businessDateProvider;
    private readonly IOptionsMonitor<QuickEntryOptions> _optionsMonitor;

    private DateOnly _currentDay;
    private int _dailyCount;

    public QuickEntryRateLimiter(
        BusinessDateProvider businessDateProvider,
        IOptionsMonitor<QuickEntryOptions> optionsMonitor)
    {
        _businessDateProvider = businessDateProvider;
        _optionsMonitor = optionsMonitor;
    }

    /// <summary>尝试消耗一次请求配额。</summary>
    public QuickEntryRateLimitResult TryAcquire()
    {
        var options = _optionsMonitor.CurrentValue;
        var maxPerMinute = Math.Max(1, options.MaxRequestsPerMinute);
        var maxPerDay = Math.Max(1, options.MaxRequestsPerDay);
        var now = _businessDateProvider.UtcNow;
        var today = _businessDateProvider.Today;

        lock (_lock)
        {
            if (_currentDay != today)
            {
                _currentDay = today;
                _dailyCount = 0;
            }

            var windowStart = now.AddMinutes(-1);

            while (_recentTimestamps.Count > 0 && _recentTimestamps.Peek() <= windowStart)
            {
                _recentTimestamps.Dequeue();
            }

            if (_dailyCount >= maxPerDay)
            {
                var nextDayStart = _businessDateProvider.ToBusinessInstant(today.AddDays(1), TimeOnly.MinValue);
                var retryAfterDay = Math.Max(60, (int)Math.Ceiling((nextDayStart - now).TotalSeconds));

                return new QuickEntryRateLimitResult(
                    false,
                    retryAfterDay,
                    $"今日快捷指令调用已达上限（{maxPerDay} 次/天），请明天再试。");
            }

            if (_recentTimestamps.Count >= maxPerMinute)
            {
                var oldest = _recentTimestamps.Peek();
                var retryAfterMinute = Math.Max(1, (int)Math.Ceiling((oldest.AddMinutes(1) - now).TotalSeconds));

                return new QuickEntryRateLimitResult(
                    false,
                    retryAfterMinute,
                    $"快捷指令调用过于频繁（上限 {maxPerMinute} 次/分钟），请稍后再试。");
            }

            _recentTimestamps.Enqueue(now);
            _dailyCount++;
            return new QuickEntryRateLimitResult(true, 0, null);
        }
    }
}
