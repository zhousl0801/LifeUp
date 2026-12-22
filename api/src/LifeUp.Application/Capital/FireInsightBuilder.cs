using System.Globalization;
using static LifeUp.Application.Capital.CapitalProjectionCalculator;

namespace LifeUp.Application.Capital;

public static class FireInsightBuilder
{
    public static FireInsightsDto Build(
        CapitalProjectionCalculator calculator,
        CapitalProjectionInput input,
        CapitalCurrentDto current,
        string activeMode,
        FireModeDto standard,
        FireModeDto lean,
        CoastFireDto coast,
        decimal savingsRatePercent,
        decimal passiveMonthlyCashflow,
        IReadOnlyList<FireExpenseCategoryDto> categories,
        IReadOnlyList<FireMilestoneDto> milestones)
    {
        var active = activeMode == "lean" ? lean : standard;
        if (active.AnnualExpense <= 0m)
        {
            return new FireInsightsDto("待设定", "补充月支出或记账满 1 个完整月后，即可为你测算专属 FIRE 路线。", [], []);
        }

        var isReached = active.Status == CapitalProjectionStatus.Reached;
        var exactProgress = active.TargetCapital > 0m
            ? current.Total / active.TargetCapital * 100m
            : 0m;
        var covered = !isReached && exactProgress is >= 25m and < 80m
            ? MatchCategories(categories, passiveMonthlyCashflow)
            : [];
        var barista = milestones.FirstOrDefault(item => item.Key == "barista");
        var withdrawalRate = input.SafeWithdrawalRatePercent ?? DefaultSafeWithdrawalRatePercent;
        var dailyWithdrawal = Round(current.Total * withdrawalRate / 100m / 365m);
        string stage;
        string headline;
        if (isReached)
        {
            stage = "已自由";
            headline = "按当前提取率估算已覆盖全部目标开销，建议定期复核支出变化与提取率假设。";
        }
        else
        {
            (stage, headline) = exactProgress switch
            {
                < 10m => ("起步期", $"当前资产可支撑 {Round1(current.Total / active.MonthlyExpense).ToString("F1", CultureInfo.InvariantCulture)} 个月的目标生活支出。"),
                < 25m => ("筑基期", $"按当前提取率估算，每日约可提取 {Money(dailyWithdrawal)}（非实际收益）。"),
                < 50m => ("加速期", DescribeBarista(input.AsOfDate, barista)),
                50m => ("半自由期", "已达到半退休线，按当前提取率估算已覆盖半数目标开销。"),
                < 80m => ("半自由期", "已跨过半退休线，按当前提取率估算已超过半数目标开销。"),
                _ => ("冲刺期", "已进入冲刺阶段，留意资产回撤与支出波动，保持积累节奏。")
            };
        }
        var suggestions = BuildSuggestions(calculator, input, activeMode, active, standard, lean, coast)
            .Take(3).ToList();
        return new FireInsightsDto(stage, headline, covered, suggestions);
    }

    private static IReadOnlyList<string> MatchCategories(
        IReadOnlyList<FireExpenseCategoryDto> categories,
        decimal passiveMonthlyCashflow)
    {
        var matched = new List<string>();
        var remaining = passiveMonthlyCashflow;
        var candidates = categories.Where(category => !category.IsExcluded && category.MonthlyAverage > 0m)
            .OrderByDescending(category => category.IsLean)
            .ThenByDescending(category => category.MonthlyAverage)
            .ThenBy(category => category.Name, StringComparer.Ordinal);
        foreach (var category in candidates)
        {
            if (category.MonthlyAverage > remaining)
            {
                continue;
            }

            matched.Add(category.Name);
            remaining -= category.MonthlyAverage;
            if (matched.Count == 3)
            {
                break;
            }
        }

        return matched;
    }

    private static IEnumerable<FireSuggestionDto> BuildSuggestions(
        CapitalProjectionCalculator calculator,
        CapitalProjectionInput input,
        string activeMode,
        FireModeDto active,
        FireModeDto standard,
        FireModeDto lean,
        CoastFireDto coast)
    {
        if (active.Status == CapitalProjectionStatus.Reached)
        {
            yield break;
        }

        var expenseSuggestion = BuildExpenseSuggestion(calculator, input, active);
        if (expenseSuggestion is not null)
        {
            yield return expenseSuggestion;
        }

        var leanSavings = standard.MonthsRemaining - lean.MonthsRemaining;
        if (activeMode == "standard"
            && lean.Status == CapitalProjectionStatus.OnTrack
            && lean.EtaMonth is not null
            && (standard.MonthsRemaining is null || leanSavings is >= 1))
        {
            var timing = standard.MonthsRemaining is not null && leanSavings is >= 1
                ? $"，较标准路线提前 {Duration(leanSavings.Value)}"
                : string.Empty;
            yield return new FireSuggestionDto(
                "Lean 假设",
                $"若按 Lean 支出假设（{Money(lean.MonthlyExpense)}/月），预计 {FormatMonth(lean.EtaMonth)}达成{timing}。");
        }

        if (coast.Achievable
            && !coast.Reached
            && coast.EtaMonth is not null
            && (active.MonthsRemaining is null || active.MonthsRemaining - coast.MonthsRemaining is >= 6))
        {
            yield return new FireSuggestionDto(
                "Coast 假设",
                $"按当前收益率与支出假设，预计 {FormatMonth(coast.EtaMonth)}达成 Coast FIRE，届时若停止追加储蓄，预计可在 {coast.TargetYear} 年达成。");
        }

        var returnSuggestion = BuildReturnSuggestion(calculator, input, active);
        if (returnSuggestion is not null)
        {
            yield return returnSuggestion;
        }
    }

    private static FireSuggestionDto? BuildExpenseSuggestion(
        CapitalProjectionCalculator calculator,
        CapitalProjectionInput input,
        FireModeDto active)
    {
        var delta = active.MonthlyExpense < 2_000m ? 200m : 500m;

        if (active.MonthlyExpense <= delta)
        {
            return null;
        }

        // 日常月支出扣减受 0 下限约束，与退休目标支出降幅不一致时须显式说明前提。
        var reducedMonthlyExpense = Math.Max(0m, input.MonthlyExpense - delta);
        var actualDailyReduction = input.MonthlyExpense - reducedMonthlyExpense;
        var reduced = calculator.CalculateFire(input with
        {
            MonthlyExpense = reducedMonthlyExpense,
            FireMonthlyExpense = active.MonthlyExpense - delta
        });
        var targetReduction = active.TargetCapital - (reduced.TargetAmount ?? 0m);
        var saved = active.MonthsRemaining - reduced.MonthsRemaining;
        var newlyReachable = active.MonthsRemaining is null
            && (reduced.Status == CapitalProjectionStatus.Reached
                || (reduced.Status == CapitalProjectionStatus.OnTrack && reduced.EtaMonth is not null));

        if (saved is not >= 1 && !newlyReachable && targetReduction <= 0m)
        {
            return null;
        }

        string premise;
        if (actualDailyReduction == delta)
        {
            premise = $"若每月少支出 {Money(delta)}（同时调低当前和退休目标支出）";
        }
        else if (actualDailyReduction > 0m)
        {
            premise = $"若当前月支出减至 ¥0（少 {Money(actualDailyReduction)}）且退休目标月支出减少 {Money(delta)}";
        }
        else
        {
            premise = $"若当前月支出保持 ¥0 且退休目标月支出减少 {Money(delta)}";
        }
        var targetClause = targetReduction > 0m
            ? $"，目标本金减少 ¥{CapitalMilestoneBuilder.FormatThreshold(targetReduction)}"
            : string.Empty;

        if (saved is >= 1)
        {
            return new FireSuggestionDto("支出试算", $"{premise}{targetClause}，预计可提前 {Duration(saved.Value)}实现财务自由。");
        }

        if (newlyReachable)
        {
            var reachableClause = reduced.Status == CapitalProjectionStatus.Reached
                ? "，按当前假设可直接覆盖目标支出"
                : $"，按当前假设预计 {FormatMonth(reduced.EtaMonth)}达成财务自由";
            return new FireSuggestionDto("支出试算", $"{premise}{targetClause}{reachableClause}。");
        }

        return new FireSuggestionDto("支出试算", $"{premise}{targetClause}。");
    }

    private static FireSuggestionDto? BuildReturnSuggestion(
        CapitalProjectionCalculator calculator,
        CapitalProjectionInput input,
        FireModeDto active)
    {
        var hypotheticalFourPercent = input.Investment <= 0m || input.InvestmentAnnualReturnPercent == 0m;
        var trial = input.Investment <= 0m
            ? calculator.CalculateFireWithPortfolioReturn(input, 4m)
            : calculator.CalculateFire(input with
            {
                InvestmentAnnualReturnPercent = hypotheticalFourPercent ? 4m : input.InvestmentAnnualReturnPercent + 1m
            });
        var assumption = input.Investment <= 0m
            ? "若组合年化按 4% 假设试算"
            : hypotheticalFourPercent
                ? "若投资年化按 4% 假设试算"
                : $"若投资年化按 {FormatRate(input.InvestmentAnnualReturnPercent + 1m)} 假设试算（较当前 +1 个百分点）";

        if (active.MonthsRemaining is int baseMonths
            && trial.MonthsRemaining is int trialMonths
            && baseMonths - trialMonths >= 1)
        {
            return new FireSuggestionDto("收益试算", $"{assumption}，预计可提前 {Duration(baseMonths - trialMonths)}实现财务自由。");
        }

        if (active.MonthsRemaining is null
            && trial.Status == CapitalProjectionStatus.OnTrack
            && trial.EtaMonth is not null)
        {
            return new FireSuggestionDto("收益试算", $"{assumption}，预计 {FormatMonth(trial.EtaMonth)}达成财务自由。");
        }

        return null;
    }

    private static string DescribeBarista(DateOnly today, FireMilestoneDto? milestone)
    {
        if (milestone is { Reached: false, Date: string date }
            && DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
        {
            var remaining = (month.Year - today.Year) * 12 + month.Month - today.Month;
            if (remaining > 0)
            {
                return $"按当前假设，预计再过 {Duration(remaining)}达到半退休。";
            }
        }

        return "已跨过筑基线，按当前假设暂无法估算半退休时间。";
    }

    private static string FormatRate(decimal value)
    {
        return $"{value.ToString("0.##", CultureInfo.InvariantCulture)}%";
    }

    private static string Duration(int months)
    {
        if (months < 12)
        {
            return $"{months} 个月";
        }

        var remaining = months % 12;
        return remaining == 0 ? $"{months / 12} 年" : $"{months / 12} 年 {remaining} 个月";
    }

    private static string FormatMonth(string? value)
    {
        return DateOnly.TryParseExact($"{value}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? $"{date.Year} 年 {date.Month} 月"
            : string.Empty;
    }

    private static string Money(decimal value)
    {
        return $"¥{value.ToString("#,0.##", CultureInfo.InvariantCulture)}";
    }
}
