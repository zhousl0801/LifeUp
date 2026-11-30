namespace LifeUp.Application.Cash;

public sealed record CashOverviewDto(
    decimal Balance,
    DateOnly AsOfDate,
    DateOnly From,
    DateOnly To,
    decimal OpeningBalance,
    decimal Inflow,
    decimal Outflow,
    decimal AdjustmentTotal,
    decimal NetChange,
    IReadOnlyList<CashActivityDto> Activities,
    int Version,
    DateOnly LedgerStartDate = default,
    decimal DailyInflow = 0m,
    decimal DailyOutflow = 0m,
    decimal DailyNet = 0m,
    decimal AssetTransferInflow = 0m,
    decimal AssetTransferOutflow = 0m,
    decimal AssetTransferNet = 0m,
    CashPlannedOutflowDto? UpcomingSip = null,
    DateOnly? CashCoverageStartDate = null,
    bool HasOpeningCoverage = true);
