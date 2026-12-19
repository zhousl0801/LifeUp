using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Assets;

namespace LifeUp.Application.Funds;

/// <summary>
/// 按基金、份额类别和分组归集持仓，统一组合与总览使用的披露日收益口径。
/// </summary>
internal static class FundPortfolioCalculator
{
    /// <summary>
    /// 计算早于当日的最近已披露基金日收益汇总；无持仓或最新披露日不早于当日时返回 null。
    /// </summary>
    internal static PriorFundDisclosureDto? CalculatePriorFundDisclosure(
        LedgerReplayData replayData,
        IReadOnlyList<BusinessFact> facts,
        DateOnly today,
        DateOnly ledgerStart)
    {
        var positions = replayData.Positions;

        if (positions.Count == 0)
        {
            return null;
        }

        var dailyProfits = CalculateDailyProfits(replayData, facts, positions, today, ledgerStart);
        var familyKeys = FundIdentity.FamilyKeys(positions);
        var summaries = positions
            .GroupBy(position => familyKeys[position.Id], StringComparer.Ordinal)
            .Select(group => AggregateDaily(group.ToList(), dailyProfits))
            .ToList();
        var disclosed = summaries
            .Where(item => item.Has && item.Date is not null)
            .ToList();

        if (disclosed.Count == 0)
        {
            return null;
        }

        var latestDate = disclosed.Max(item => item.Date!.Value);

        if (latestDate >= today)
        {
            return null;
        }

        var latest = disclosed
            .Where(item => item.Date == latestDate)
            .ToList();
        var total = summaries.Count;

        return new PriorFundDisclosureDto(
            latestDate,
            decimal.Round(latest.Sum(item => item.Profit), 2),
            latest.Count,
            total,
            total > 0 && latest.Count == total);
    }

    internal static Dictionary<Guid, (decimal? Profit, DateOnly? Date)> CalculateDailyProfits(
        LedgerReplayData replayData,
        IReadOnlyList<BusinessFact> facts,
        IReadOnlyList<FundPosition> positions,
        DateOnly today,
        DateOnly ledgerStart)
    {
        var activeIds = facts.Where(fact => !fact.IsReversed).Select(fact => fact.Id).ToHashSet();
        var dateByPosition = positions.ToDictionary(
            position => position.Id,
            position => ResolveLatestDisclosureDate(replayData, position, today, activeIds));
        var result = new Dictionary<Guid, (decimal? Profit, DateOnly? Date)>();

        foreach (var group in positions
            .Where(position => dateByPosition[position.Id] is not null)
            .GroupBy(position => dateByPosition[position.Id]!.Value))
        {
            var groupPositions = group.ToList();
            var profits = FundReturnService.CalculateDailyProfitsForDate(
                replayData,
                facts,
                groupPositions,
                group.Key,
                today,
                ledgerStart);

            foreach (var position in groupPositions)
            {
                result[position.Id] = (profits.GetValueOrDefault(position.Id), group.Key);
            }
        }

        foreach (var position in positions)
        {
            if (!result.ContainsKey(position.Id))
            {
                result[position.Id] = (null, null);
            }
        }

        return result;
    }

    private static DateOnly? ResolveLatestDisclosureDate(
        LedgerReplayData replayData,
        FundPosition position,
        DateOnly today,
        IReadOnlySet<Guid> activeIds)
    {
        return replayData.Prices
            .Where(price => !price.IsSuperseded
                && price.AssetType == AssetType.Fund
                && price.FundPositionId == position.Id
                && price.EffectiveDate <= today
                && (price.SourceTransactionId is null || activeIds.Contains(price.SourceTransactionId.Value)))
            .Select(price => (DateOnly?)price.EffectiveDate)
            .Max();
    }

    internal static decimal? DailyProfitRate(decimal profit, decimal value)
    {
        var baseline = value - profit;
        return baseline > 0 ? decimal.Round(profit / baseline * 100m, 2) : null;
    }

    private static (decimal Profit, DateOnly? Date, bool Has) AggregateDaily(
        IReadOnlyList<FundPosition> members,
        IReadOnlyDictionary<Guid, (decimal? Profit, DateOnly? Date)> dailyProfits)
    {
        var entries = members
            .Select(member => dailyProfits.GetValueOrDefault(member.Id))
            .Where(entry => entry.Date is not null && entry.Profit is not null)
            .ToList();

        if (entries.Count == 0)
        {
            return (0m, null, false);
        }

        var date = entries.Max(entry => entry.Date!.Value);
        var onDate = entries.Where(entry => entry.Date == date).ToList();

        return (decimal.Round(onDate.Sum(entry => entry.Profit!.Value), 2), date, onDate.Count == members.Count);
    }

    internal static IReadOnlyList<FundSummaryDto> BuildFundSummaries(
        IReadOnlyList<FundPosition> positions,
        IReadOnlyList<PendingFundBuyDto> pendingBuys,
        IReadOnlyList<PendingFundArrivalDto> pendingArrivals,
        IReadOnlyDictionary<Guid, HoldingReplay> replayStates,
        IReadOnlyDictionary<Guid, string> groupNames,
        IReadOnlyDictionary<Guid, (decimal? Profit, DateOnly? Date)> dailyProfits)
    {
        var pendingBuyAmounts = pendingBuys
            .GroupBy(item => item.PositionId)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Amount));
        var pendingArrivalAmounts = pendingArrivals
            .GroupBy(item => item.PositionId)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Amount));

        var familyKeys = FundIdentity.FamilyKeys(positions);
        var effectiveGroupIds = FundIdentity.EffectiveGroupIds(positions);

        return positions
            .GroupBy(position => familyKeys[position.Id], StringComparer.Ordinal)
            .Select(group =>
            {
                var members = group.OrderBy(position => position.ShareClass).ThenBy(position => position.Platform).ToList();
                var classes = members
                    .GroupBy(FundIdentity.ClassKey, StringComparer.Ordinal)
                    .Select(classGroup =>
                    {
                        var classMembers = classGroup
                            .OrderBy(position => position.Platform)
                            .ThenBy(position => position.Id)
                            .ToList();
                        var netValues = classMembers.Select(position => position.NetValue).Distinct().ToList();
                        var netValueDates = classMembers.Select(position => position.NetValueDate).Distinct().ToList();
                        var classValue = decimal.Round(classMembers.Sum(position => position.Value), 2);
                        var (classDailyProfit, classDailyProfitDate, classHasDailyProfit) =
                            AggregateDaily(classMembers, dailyProfits);

                        return new FundShareClassDto(
                            string.IsNullOrWhiteSpace(classMembers[0].ShareClass) ? null : FundIdentity.Normalize(classMembers[0].ShareClass),
                            decimal.Round(classMembers.Sum(position => position.Shares), 4),
                            decimal.Round(classMembers.Sum(position => position.Cost), 2),
                            classValue,
                            decimal.Round(classMembers.Sum(position => position.HoldingProfit), 2),
                            decimal.Round(classMembers.Sum(position => position.TotalRealizedProfit), 2),
                            netValues.Count == 1 ? netValues[0] : null,
                            netValueDates.Count == 1 ? netValueDates[0] : null,
                            classMembers.Select(position => new FundPlatformHoldingDto(
                                position.Id,
                                position.Platform,
                                position.Name,
                                position.Code,
                                position.ShareClass,
                                position.Shares,
                                position.Cost,
                                position.NetValue,
                                position.NetValueDate,
                                position.Value,
                                position.HoldingProfit,
                                position.TotalRealizedProfit,
                                replayStates[position.Id].Value is not null,
                                position.ConfirmationDelayDays,
                                dailyProfits.GetValueOrDefault(position.Id).Profit ?? 0m,
                                dailyProfits.GetValueOrDefault(position.Id).Profit is decimal positionDailyProfit
                                    ? DailyProfitRate(positionDailyProfit, position.Value)
                                    : null,
                                position.PriorRealizedProfit,
                                dailyProfits.GetValueOrDefault(position.Id).Profit is not null,
                                dailyProfits.GetValueOrDefault(position.Id).Date)).ToList(),
                            classGroup.Key,
                            classMembers[0].Code,
                            string.IsNullOrWhiteSpace(classMembers[0].Code) ? "按规范化基金名称和类别匹配" : "按基金代码和类别匹配",
                            classDailyProfit,
                            classHasDailyProfit ? DailyProfitRate(classDailyProfit, classValue) : null,
                            classHasDailyProfit,
                            classDailyProfitDate);
                    })
                    .OrderBy(fundClass => fundClass.ShareClass, StringComparer.Ordinal)
                    .ToList();
                var pendingBuyAmount = members.Sum(position => pendingBuyAmounts.GetValueOrDefault(position.Id));
                var pendingArrivalAmount = members.Sum(position => pendingArrivalAmounts.GetValueOrDefault(position.Id));
                // 待确认的份额在 T 日就定了，估值要按 T 日净值折算，不能拿承诺金额顶替。
                var pendingBuyValue = decimal.Round(members.Sum(position => replayStates[position.Id].PendingValue), 2);
                var value = decimal.Round(members.Sum(position => position.Value), 2);
                var (dailyProfit, dailyProfitDate, hasDailyProfit) = AggregateDaily(members, dailyProfits);
                var groupId = effectiveGroupIds[members[0].Id];
                var platformCount = members
                    .Select(position => position.Platform)
                    .Where(platform => !string.IsNullOrWhiteSpace(platform))
                    .Distinct(StringComparer.Ordinal)
                    .Count();

                return new FundSummaryDto(
                    group.Key,
                    members[0].Name,
                    groupId,
                    groupId is null ? null : groupNames.GetValueOrDefault(groupId.Value),
                    value,
                    decimal.Round(members.Sum(position => position.Cost), 2),
                    decimal.Round(members.Sum(position => position.HoldingProfit), 2),
                    decimal.Round(members.Sum(position => position.TotalRealizedProfit), 2),
                    decimal.Round(pendingBuyAmount, 2),
                    decimal.Round(pendingArrivalAmount, 2),
                    decimal.Round(value + pendingBuyValue + pendingArrivalAmount, 2),
                    platformCount,
                    members.Max(position => position.NetValueDate),
                    members.All(position => replayStates[position.Id].CanRebuild),
                    members.All(position => replayStates[position.Id].Value is not null),
                    classes,
                    dailyProfit,
                    hasDailyProfit ? DailyProfitRate(dailyProfit, value) : null,
                    hasDailyProfit,
                    dailyProfitDate);
            })
            .OrderBy(fund => fund.Name, StringComparer.Ordinal)
            .ToList();
    }

    internal static IReadOnlyList<FundGroupDto> BuildGroupSummaries(
        IReadOnlyList<FundGroup> groups,
        IReadOnlyList<FundSummaryDto> funds)
    {
        return groups
            .Select(group => new FundGroupDto(
                group.Id,
                group.Name,
                group.SortOrder,
                funds.Count(fund => fund.GroupId == group.Id),
                funds.Where(fund => fund.GroupId == group.Id).Sum(fund => fund.Classes.Sum(fundClass => fundClass.Platforms.Count)),
                decimal.Round(funds.Where(fund => fund.GroupId == group.Id).Sum(fund => fund.Value), 2)))
            .ToList();
    }
}
