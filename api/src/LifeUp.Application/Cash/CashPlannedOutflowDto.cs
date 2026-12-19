namespace LifeUp.Application.Cash;

/// <summary>
/// 近期自动定投待扣款汇总，用于评估当前现金池的安全垫。
/// </summary>
public sealed record CashPlannedOutflowDto(
    int ActivePlanCount,
    decimal Next7DaysAmount,
    int Next7DaysCount,
    decimal MonthRemainingAmount,
    int MonthRemainingCount,
    decimal ManualActionAmount = 0m,
    int ManualActionCount = 0,
    decimal OverduePendingAmount = 0m,
    int OverduePendingCount = 0);
