namespace LifeUp.Application.Provident;

public sealed record ProvidentOverviewDto(
    bool IsConfigured,
    decimal Balance,
    DateOnly AsOfDate,
    decimal MonthDeposit,
    decimal MonthWithdrawal,
    decimal NetChange,
    IReadOnlyList<ProvidentActivityDto> Activities,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    decimal OpeningBalance = 0m,
    decimal ClosingBalance = 0m,
    bool HasOpeningCoverage = false,
    DateOnly? CoverageStartDate = null,
    bool HasOpening = false,
    bool CanSetOpeningToday = false,
    decimal YearDeposit = 0m,
    decimal YearWithdrawal = 0m,
    decimal YearNetChange = 0m);
