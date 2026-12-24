using LifeUp.Application.Plans;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Ledgers;
using LifeUp.Domain.Plans;

namespace LifeUp.Application.Quotes;

/// <summary>
/// 自动行情刷新策略，按北京时间交易窗口、披露窗口及重试间隔筛选待检查持仓。
/// </summary>
public static class AutomaticQuoteRefreshPolicy
{
    private static readonly TimeZoneInfo s_businessTimeZone = TimeZoneInfo.FindSystemTimeZoneById(Ledger.DefaultTimeZone);
    private static readonly TimeOnly s_domesticEveningStart = new(18, 0);
    private static readonly TimeOnly s_qdiiMiddayStart = new(12, 0);
    private static readonly TimeOnly s_morningOpen = new(9, 15);
    private static readonly TimeOnly s_morningClose = new(11, 30);
    private static readonly TimeOnly s_afternoonOpen = new(13, 0);
    private static readonly TimeOnly s_afternoonClose = new(15, 0);
    private static readonly TimeOnly s_postCloseStart = new(15, 5);

    private static readonly TimeSpan s_fundDaytimeRetryInterval = TimeSpan.FromMinutes(120);
    private static readonly TimeSpan s_fundEveningRetryInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan s_qdiiRetryInterval = TimeSpan.FromMinutes(120);
    private static readonly TimeSpan s_stockIntradayInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan s_stockMiddayRetryInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan s_stockPostCloseRetryInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan s_stockOffSessionRetryInterval = TimeSpan.FromMinutes(30);

    /// <summary>
    /// 判断指定基金持仓在当前时刻是否需要发起自动净值检查。
    /// </summary>
    /// <remarks>
    /// 境内普通基金以交易日 18:00 切换披露窗口（窗口前每 120 分钟、窗口起每 30 分钟补查；周末及节假日维持 120 分钟）；
    /// QDII 基金按昨日及更早 CN/US/HK 任一开市日判定，并在交易日 12:00 切换窗口（每 120 分钟补查）。
    /// 仅当 <see cref="FundPosition.LastQuoteError"/> 为空且存在匹配当前净值、非手工来源的有效 <see cref="PriceObservation"/> 时跳过。
    /// </remarks>
    public static bool ShouldRefreshFund(
        FundPosition position,
        PriceObservation? latestObservation,
        DateTimeOffset now,
        DateOnly today,
        TradingCalendar calendar)
    {
        if (string.IsNullOrWhiteSpace(position.Code))
        {
            return false;
        }

        var localTime = BusinessTime(now);
        var isTradingDay = IsChinaTradingDay(calendar, today);
        var isQdii = FundProfileRules.IsQdii(position.Name, null);

        if (isQdii)
        {
            return ShouldRefreshQdiiFund(position, latestObservation, now, today, localTime, isTradingDay, calendar);
        }

        return ShouldRefreshDomesticFund(position, latestObservation, now, today, localTime, isTradingDay, calendar);
    }

    /// <summary>
    /// 判断指定股票持仓在当前时刻是否需要发起自动行情检查。
    /// </summary>
    /// <remarks>
    /// 仅对 <see cref="StockPosition.Shares"/> 大于 0 的持仓生效；按盘前、上午盘中（09:15–11:30）、
    /// 午休（11:30–13:00）、下午盘中（13:00–15:00）、收盘缓冲（15:00–15:05 暂停自动请求）、
    /// 盘后（15:05 起）与休市日分别控制窗口首查及重试间隔。
    /// 收市确认依赖进程内 <see cref="StockCloseConfirmationCache"/>：若存在同步错误允许补查，
    /// 服务重启后会在下一次满足节流或进入新窗口时重新确认一次。
    /// </remarks>
    public static bool ShouldRefreshStock(
        StockPosition position,
        PriceObservation? latestObservation,
        DateTimeOffset now,
        DateOnly today,
        TradingCalendar calendar,
        StockCloseConfirmationCache closeCache)
    {
        if (position.Shares <= 0m)
        {
            return false;
        }

        var localTime = BusinessTime(now);
        var isTradingDay = IsChinaTradingDay(calendar, today);

        if (!isTradingDay)
        {
            var lastTradingDay = LastChinaTradingDay(calendar, today.AddDays(-1));

            if (closeCache.IsConfirmed(position, latestObservation, lastTradingDay, StockCloseConfirmationStage.DayClose, now))
            {
                return false;
            }

            return IsAttemptDue(position.LastQuoteAttemptAt, now, ToBusinessInstant(today, TimeOnly.MinValue), s_stockOffSessionRetryInterval);
        }

        if (localTime < s_morningOpen)
        {
            var previousTradingDay = PreviousChinaTradingDay(calendar, today);

            if (closeCache.IsConfirmed(position, latestObservation, previousTradingDay, StockCloseConfirmationStage.DayClose, now))
            {
                return false;
            }

            return IsAttemptDue(position.LastQuoteAttemptAt, now, ToBusinessInstant(today, TimeOnly.MinValue), s_stockOffSessionRetryInterval);
        }

        if (localTime < s_morningClose)
        {
            return IsAttemptDue(position.LastQuoteAttemptAt, now, ToBusinessInstant(today, s_morningOpen), s_stockIntradayInterval);
        }

        if (localTime < s_afternoonOpen)
        {
            if (closeCache.IsConfirmed(position, latestObservation, today, StockCloseConfirmationStage.MorningClose, now))
            {
                return false;
            }

            return IsAttemptDue(position.LastQuoteAttemptAt, now, ToBusinessInstant(today, s_morningClose), s_stockMiddayRetryInterval);
        }

        if (localTime < s_afternoonClose)
        {
            return IsAttemptDue(position.LastQuoteAttemptAt, now, ToBusinessInstant(today, s_afternoonOpen), s_stockIntradayInterval);
        }

        if (localTime < s_postCloseStart)
        {
            // 15:00 至 15:05 留出行情源延迟缓冲：已确认收盘则跳过，未确认则等待 15:05 起正式补查。
            return false;
        }

        if (closeCache.IsConfirmed(position, latestObservation, today, StockCloseConfirmationStage.DayClose, now))
        {
            return false;
        }

        return IsAttemptDue(position.LastQuoteAttemptAt, now, ToBusinessInstant(today, s_postCloseStart), s_stockPostCloseRetryInterval);
    }

    internal static bool IsManualSource(string? source)
    {
        return string.IsNullOrWhiteSpace(source)
            || string.Equals(source.Trim(), "manual", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldRefreshDomesticFund(
        FundPosition position,
        PriceObservation? latestObservation,
        DateTimeOffset now,
        DateOnly today,
        TimeOnly localTime,
        bool isTradingDay,
        TradingCalendar calendar)
    {
        DateOnly expectedDate;
        DateTimeOffset windowStart;
        TimeSpan interval;

        if (!isTradingDay)
        {
            expectedDate = LastChinaTradingDay(calendar, today.AddDays(-1));
            windowStart = ToBusinessInstant(today, TimeOnly.MinValue);
            interval = s_fundDaytimeRetryInterval;
        }
        else if (localTime < s_domesticEveningStart)
        {
            expectedDate = PreviousChinaTradingDay(calendar, today);
            windowStart = ToBusinessInstant(today, TimeOnly.MinValue);
            interval = s_fundDaytimeRetryInterval;
        }
        else
        {
            expectedDate = today;
            windowStart = ToBusinessInstant(today, s_domesticEveningStart);
            interval = s_fundEveningRetryInterval;
        }

        if (HasCredibleExternalNetValue(position, latestObservation, expectedDate))
        {
            return false;
        }

        return IsAttemptDue(position.LastQuoteAttemptAt, now, windowStart, interval);
    }

    private static bool ShouldRefreshQdiiFund(
        FundPosition position,
        PriceObservation? latestObservation,
        DateTimeOffset now,
        DateOnly today,
        TimeOnly localTime,
        bool isTradingDay,
        TradingCalendar calendar)
    {
        // QDII 覆盖海外市场，不能仅按中国交易日倒推，取昨日及更早任意主要市场（CN/US/HK）开市日。
        var expectedDate = LastAnyMarketTradingDay(calendar, today.AddDays(-1));

        if (HasCredibleExternalNetValue(position, latestObservation, expectedDate))
        {
            return false;
        }

        DateTimeOffset windowStart;

        if (isTradingDay && localTime >= s_qdiiMiddayStart)
        {
            windowStart = ToBusinessInstant(today, s_qdiiMiddayStart);
        }
        else
        {
            windowStart = ToBusinessInstant(today, TimeOnly.MinValue);
        }

        return IsAttemptDue(position.LastQuoteAttemptAt, now, windowStart, s_qdiiRetryInterval);
    }

    private static bool HasCredibleExternalNetValue(
        FundPosition position,
        PriceObservation? latestObservation,
        DateOnly expectedDate)
    {
        if (position.LastQuoteError is not null || latestObservation is null || latestObservation.IsSuperseded)
        {
            return false;
        }

        if (IsManualSource(latestObservation.Source))
        {
            return false;
        }

        if (latestObservation.EffectiveDate < expectedDate)
        {
            return false;
        }

        return latestObservation.EffectiveDate == position.NetValueDate
            && latestObservation.Price == position.NetValue;
    }

    private static bool IsAttemptDue(
        DateTimeOffset? lastAttempt,
        DateTimeOffset now,
        DateTimeOffset windowStart,
        TimeSpan interval)
    {
        if (lastAttempt is null)
        {
            return true;
        }

        if (lastAttempt.Value < windowStart)
        {
            return true;
        }

        return now >= lastAttempt.Value + interval;
    }

    private static DateOnly PreviousChinaTradingDay(TradingCalendar calendar, DateOnly date)
    {
        return LastChinaTradingDay(calendar, date.AddDays(-1));
    }

    private static DateOnly LastChinaTradingDay(TradingCalendar calendar, DateOnly date)
    {
        for (var remaining = 366; remaining >= 0; remaining--)
        {
            if (IsChinaTradingDay(calendar, date))
            {
                return date;
            }

            date = date.AddDays(-1);
        }

        throw new InvalidOperationException("未找到最近的中国交易日。");
    }

    private static DateOnly LastAnyMarketTradingDay(TradingCalendar calendar, DateOnly date)
    {
        for (var remaining = 366; remaining >= 0; remaining--)
        {
            var day = calendar.GetDay(date);

            if (day.Markets.Any(market => market.IsOpen))
            {
                return date;
            }

            date = date.AddDays(-1);
        }

        throw new InvalidOperationException("未找到最近的境内外交易日。");
    }

    private static bool IsChinaTradingDay(TradingCalendar calendar, DateOnly date)
    {
        return calendar.IsTradingDay(date, AutoPlanTradingScope.China);
    }

    private static DateTimeOffset ToBusinessInstant(DateOnly date, TimeOnly time)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, s_businessTimeZone);
        return new DateTimeOffset(utc);
    }

    private static TimeOnly BusinessTime(DateTimeOffset now)
    {
        return TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, s_businessTimeZone).DateTime);
    }
}
