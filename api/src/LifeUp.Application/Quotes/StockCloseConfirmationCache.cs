using System.Collections.Concurrent;
using LifeUp.Domain.Assets;

namespace LifeUp.Application.Quotes;

/// <summary>
/// 股票收市确认阶段。
/// </summary>
public enum StockCloseConfirmationStage
{
    MorningClose,
    DayClose
}

/// <summary>
/// 进程内股票收市确认与同日行情时间顺序证据缓存。
/// </summary>
/// <remarks>
/// 证据仅保存在进程内存中，服务重启后清空；重启后的下一次有效检查（满足节流间隔或进入新窗口）
/// 会重新获取并确认一次，确认后再次停止。
/// </remarks>
public sealed class StockCloseConfirmationCache
{
    private static readonly TimeOnly s_morningCloseTime = new(11, 30);
    private static readonly TimeOnly s_dayCloseTime = new(15, 0);
    private static readonly TimeSpan s_retentionPeriod = TimeSpan.FromDays(45);
    private static readonly TimeSpan s_pruneInterval = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<StockEvidenceKey, StockQuoteEvidence> _evidence = new();
    private long _lastPruneTicks;

    /// <summary>
    /// 判断指定持仓在目标交易日是否已具备可信的收市确认证据。
    /// </summary>
    /// <remarks>
    /// 证据须匹配当前持仓价格、日期、最新生效的非手工 <see cref="PriceObservation"/> 及观测版本；
    /// 若存在 <see cref="StockPosition.LastQuoteError"/>，则视为未确认以允许自动刷新继续补查。
    /// </remarks>
    public bool IsConfirmed(
        StockPosition position,
        PriceObservation? latestObservation,
        DateOnly expectedDate,
        StockCloseConfirmationStage stage,
        DateTimeOffset now)
    {
        PruneExpiredIfDue(now);

        if (!TryGetValidEvidence(
            position,
            latestObservation,
            expectedDate,
            now,
            requireNoQuoteError: true,
            out var evidence))
        {
            return false;
        }

        var requiredTime = stage == StockCloseConfirmationStage.MorningClose
            ? s_morningCloseTime
            : s_dayCloseTime;

        return evidence.QuoteTime >= requiredTime;
    }

    /// <summary>
    /// 判断同交易日新收到的外部行情是否早于或缺失时间于当前已生效观测证据。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="IsConfirmed"/> 解耦：仅校验缓存证据是否仍对应当前生效观测，
    /// 不因 <see cref="StockPosition.LastQuoteError"/> 非空而失效。刷新失败未改变生效价格与观测时，
    /// 原同日时间顺序保护必须继续生效。
    /// </remarks>
    public bool ShouldRejectStaleSameDayQuote(
        StockPosition position,
        ExternalStockQuote quote,
        PriceObservation? latestObservation,
        DateTimeOffset now)
    {
        PruneExpiredIfDue(now);

        if (!TryGetValidEvidence(
            position,
            latestObservation,
            quote.PriceDate,
            now,
            requireNoQuoteError: false,
            out var evidence))
        {
            return false;
        }

        if (quote.QuoteTime is null)
        {
            return true;
        }

        return quote.QuoteTime.Value < evidence.QuoteTime;
    }

    /// <summary>
    /// 在外部行情成功落库后，结合最终生效的观测记录写入或推进同日时间证据。
    /// </summary>
    /// <remarks>
    /// 忽略无时间戳或来源为手工（<c>manual</c>）的报价；同一观测版本与价格来源下不会回退至更早时间戳。
    /// </remarks>
    public void RecordQuote(
        StockPosition position,
        ExternalStockQuote quote,
        PriceObservation latestObservation,
        DateTimeOffset now)
    {
        if (quote.QuoteTime is null || AutomaticQuoteRefreshPolicy.IsManualSource(quote.Source))
        {
            return;
        }

        if (latestObservation.IsSuperseded
            || latestObservation.EffectiveDate != quote.PriceDate
            || latestObservation.Price != quote.Price
            || !string.Equals(latestObservation.Source, quote.Source, StringComparison.Ordinal))
        {
            return;
        }

        if (position.PriceDate != quote.PriceDate || position.Price != quote.Price)
        {
            return;
        }

        PruneExpiredIfDue(now);

        var key = CreateKey(position, quote.PriceDate);
        var candidate = new StockQuoteEvidence(
            quote.QuoteTime.Value,
            quote.Price,
            quote.Source,
            latestObservation.RevisionOrder,
            now);

        _evidence.AddOrUpdate(
            key,
            candidate,
            (_, existing) =>
            {
                var matchesCurrentRevision = existing.ObservationRevision == candidate.ObservationRevision
                    && existing.Price == candidate.Price
                    && string.Equals(existing.Source, candidate.Source, StringComparison.Ordinal);

                if (matchesCurrentRevision && candidate.QuoteTime < existing.QuoteTime)
                {
                    return existing;
                }

                return candidate;
            });
    }

    private bool TryGetValidEvidence(
        StockPosition position,
        PriceObservation? latestObservation,
        DateOnly priceDate,
        DateTimeOffset now,
        bool requireNoQuoteError,
        out StockQuoteEvidence evidence)
    {
        evidence = default!;

        if (position.PriceDate != priceDate)
        {
            return false;
        }

        if (requireNoQuoteError && position.LastQuoteError is not null)
        {
            return false;
        }

        if (latestObservation is null || latestObservation.IsSuperseded)
        {
            return false;
        }

        if (AutomaticQuoteRefreshPolicy.IsManualSource(latestObservation.Source))
        {
            return false;
        }

        if (latestObservation.EffectiveDate != priceDate || latestObservation.Price != position.Price)
        {
            return false;
        }

        var key = CreateKey(position, priceDate);

        if (!_evidence.TryGetValue(key, out var stored))
        {
            return false;
        }

        if (stored.RecordedAt < now - s_retentionPeriod)
        {
            _evidence.TryRemove(new KeyValuePair<StockEvidenceKey, StockQuoteEvidence>(key, stored));
            return false;
        }

        if (stored.ObservationRevision != latestObservation.RevisionOrder
            || stored.Price != position.Price
            || !string.Equals(stored.Source, latestObservation.Source, StringComparison.Ordinal))
        {
            return false;
        }

        evidence = stored;
        return true;
    }

    private void PruneExpiredIfDue(DateTimeOffset now)
    {
        var nowTicks = now.UtcTicks;
        var lastTicks = Interlocked.Read(ref _lastPruneTicks);

        if (lastTicks != 0 && Math.Abs(nowTicks - lastTicks) < s_pruneInterval.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastPruneTicks, nowTicks, lastTicks) != lastTicks)
        {
            return;
        }

        var cutoff = now - s_retentionPeriod;

        foreach (var pair in _evidence)
        {
            if (pair.Value.RecordedAt < cutoff)
            {
                _evidence.TryRemove(new KeyValuePair<StockEvidenceKey, StockQuoteEvidence>(pair.Key, pair.Value));
            }
        }
    }

    private static StockEvidenceKey CreateKey(StockPosition position, DateOnly priceDate)
    {
        return new StockEvidenceKey(
            position.LedgerId,
            position.Id,
            position.Market,
            position.Code,
            priceDate);
    }

    private readonly record struct StockEvidenceKey(
        Guid LedgerId,
        Guid PositionId,
        StockMarket Market,
        string Code,
        DateOnly PriceDate);

    private sealed record StockQuoteEvidence(
        TimeOnly QuoteTime,
        decimal Price,
        string Source,
        long ObservationRevision,
        DateTimeOffset RecordedAt);
}
