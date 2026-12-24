namespace LifeUp.Application.Quotes;

public enum QuoteRefreshScope
{
    All,
    Funds,
    Gold,
    Stocks
}

public enum QuoteRefreshMode
{
    Manual,
    Automatic
}

public sealed record QuoteRefreshRequest(
    QuoteRefreshScope Scope = QuoteRefreshScope.All,
    QuoteRefreshMode Mode = QuoteRefreshMode.Manual);

public sealed record QuoteRefreshItemDto(
    string AssetType,
    Guid? PositionId,
    string Name,
    string? Code,
    string? Platform,
    bool Success,
    bool Updated,
    int Attempts,
    string? Source,
    decimal? Price,
    DateOnly? EffectiveDate,
    DateTimeOffset? LastAttemptAt,
    string? Error,
    bool StatusChanged = false);

public sealed record QuoteRefreshRunDto(
    string Trigger,
    QuoteRefreshScope? Scope,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    long DurationMs,
    int FundAttempted,
    int FundSucceeded,
    int FundFailed,
    int GoldAttempted,
    int GoldSucceeded,
    int GoldFailed,
    int StockAttempted,
    int StockSucceeded,
    int StockFailed,
    int Updated,
    IReadOnlyList<QuoteRefreshItemDto> Items,
    IReadOnlyList<string> Errors,
    int ConfirmedBuys = 0,
    bool BusinessChanged = false,
    bool StatusChanged = false,
    IReadOnlyList<QuoteRefreshScope>? CoveredScopes = null,
    long BusinessChangeVersion = 0,
    long StatusChangeVersion = 0);

public sealed record QuoteStatusItemDto(
    string AssetType,
    Guid? PositionId,
    string Name,
    string? Code,
    string? Platform,
    decimal? Price,
    DateOnly? PriceDate,
    DateTimeOffset? LastAttemptAt,
    string? LastSource,
    string? LastError,
    string Status);

public sealed record QuoteStatusDto(
    bool SchedulerEnabled,
    int IntervalSeconds,
    DateTimeOffset? NextRunAt,
    bool IsRunning,
    QuoteRefreshRunDto? LastRun,
    IReadOnlyList<QuoteStatusItemDto> Items,
    DateTimeOffset CheckedAt,
    long BusinessChangeVersion = 0,
    long StatusChangeVersion = 0);
