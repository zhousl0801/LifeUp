using LifeUp.Domain.Plans;

namespace LifeUp.Application.Plans;

/// <summary>
/// 同一批次读取的定投计划及全部期次，包括用于去重的已完成和已跳过期次。
/// </summary>
public sealed record FundSipPlanOccurrences(AutoPlan Plan, IReadOnlyList<PlanOccurrence> Occurrences);
