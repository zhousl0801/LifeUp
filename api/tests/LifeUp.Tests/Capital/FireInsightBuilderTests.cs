using LifeUp.Application.Capital;

namespace LifeUp.Tests.Capital;

public sealed class FireInsightBuilderTests
{
    private static readonly DateOnly AsOf = new(2026, 11, 12);

    [Theory]
    [InlineData(0, 0, "待设定", "完整月")]
    [InlineData(1_000, 10_000, "起步期", "10.0 个月")]
    [InlineData(1_000, 30_000, "筑基期", "¥3.29")]
    [InlineData(1_000, 75_000, "加速期", "半退休")]
    [InlineData(1_000, 150_000, "半自由期", "半退休线")]
    [InlineData(1_000, 240_000, "冲刺期", "冲刺阶段")]
    [InlineData(1_000, 300_000, "已自由", "全部目标开销")]
    public void Build_DescribesEveryStageWithoutRepeatingHeroMetrics(decimal expense, decimal assets, string stage, string headlineFragment)
    {
        var input = CreateInput(cash: assets, expense: expense);

        var insights = Build(input);

        Assert.Equal(stage, insights.Stage);
        Assert.Contains(headlineFragment, insights.Headline);
        Assert.DoesNotContain("被动收入", insights.Headline);
        Assert.DoesNotContain("被动现金流", insights.Headline);
        Assert.DoesNotContain("50%", insights.Headline);
        if (expense == 0m)
        {
            Assert.Empty(insights.CoveredCategories);
            Assert.Empty(insights.Suggestions);
        }
    }

    [Fact]
    public void Build_MatchesLeanFirstThenOtherAffordableCategoriesWithoutRepeatingInHeadline()
    {
        var input = CreateInput(cash: 90_000m, expense: 1_000m);
        var categories = new FireExpenseCategoryDto[]
        {
            new("较贵刚性", "固定", 400m, true, true, false),
            new("房租", "固定", 150m, true, true, false),
            new("日用", "必要", 110m, true, true, false),
            new("娱乐", null, 250m, false, false, false),
            new("阅读", null, 40m, false, false, false),
            new("礼物", null, 10m, false, false, true),
            new("交通", null, 0m, true, true, false)
        };

        var insights = Build(input, categories: categories);

        Assert.Equal(["房租", "日用", "阅读"], insights.CoveredCategories);
        Assert.DoesNotContain("房租", insights.Headline);
        Assert.DoesNotContain("日用", insights.Headline);
        Assert.DoesNotContain("阅读", insights.Headline);
        Assert.DoesNotContain("¥300", insights.Headline);
        Assert.Contains("1 年 8 个月", insights.Headline);
    }

    [Fact]
    public void Build_ProvidesThreeHighestPrioritySuggestionsWithExplicitAssumptions()
    {
        var input = CreateInput(investment: 100_000m, expense: 3_000m, income: 7_500m, investmentReturn: 6m);

        var insights = Build(input, activeMode: "standard", leanExpense: 2_000m, coastYear: 2051, savingsRate: 60m);

        Assert.Equal(["支出试算", "Lean 假设", "Coast 假设"], insights.Suggestions.Select(item => item.Badge));
        Assert.Contains("若每月少支出 ¥500（同时调低当前和退休目标支出）", insights.Suggestions[0].Text);
        Assert.Contains("¥15 万", insights.Suggestions[0].Text);
        Assert.Contains("预计可提前", insights.Suggestions[0].Text);
        Assert.Contains("实现财务自由", insights.Suggestions[0].Text);
        Assert.Contains("若按 Lean 支出假设（¥2,000/月）", insights.Suggestions[1].Text);
        Assert.Contains("较标准路线提前", insights.Suggestions[1].Text);
        Assert.Contains("按当前收益率与支出假设", insights.Suggestions[2].Text);
        Assert.Contains("2051 年", insights.Suggestions[2].Text);
    }

    [Theory]
    [InlineData(100_000, 0, 0, "若组合年化按 4% 假设试算")]
    [InlineData(0, 100_000, 0, "若投资年化按 4% 假设试算")]
    [InlineData(0, 100_000, 3, "若投资年化按 4% 假设试算（较当前 +1 个百分点）")]
    public void Build_QuantifiesReturnTrialNeutrallyAndDropsHighSavingsCheer(
        decimal cash, decimal investment, decimal investmentReturn, string returnAssumption)
    {
        var input = CreateInput(cash, investment, expense: 1_000m, investmentReturn: investmentReturn);

        var insights = Build(input, savingsRate: 50m);

        Assert.Equal(["支出试算", "收益试算"], insights.Suggestions.Select(item => item.Badge));
        Assert.Contains("¥200", insights.Suggestions[0].Text);
        Assert.Contains(returnAssumption, insights.Suggestions[1].Text);
        Assert.Contains("预计可提前", insights.Suggestions[1].Text);
        Assert.DoesNotContain("提高", insights.Suggestions[1].Text);
        Assert.DoesNotContain(insights.Suggestions, item => item.Badge == "高储蓄率");
    }

    [Fact]
    public void Build_ExpenseTrialDisclosesZeroFloorWhenCurrentExpenseIsLowerThanDelta()
    {
        var input = CreateInput(cash: 100_000m, expense: 200m, income: 2_000m) with
        {
            FireMonthlyExpense = 3_000m
        };

        var insights = Build(input, activeMode: "standard", leanExpense: 3_000m);
        var expenseSuggestion = Assert.Single(insights.Suggestions, item => item.Badge == "支出试算");

        Assert.Contains("当前月支出减至 ¥0（少 ¥200）", expenseSuggestion.Text);
        Assert.Contains("退休目标月支出减少 ¥500", expenseSuggestion.Text);
        Assert.Contains("¥15 万", expenseSuggestion.Text);
    }

    [Fact]
    public void Build_UnreachableGoalTurningReachableReportsEtaWithoutFabricatingSavedTime()
    {
        var expenseOnly = CreateInput(cash: 100_000m, expense: 2_000m, income: 1_800m);
        var expenseInsights = Build(expenseOnly);
        var expenseTrial = Assert.Single(expenseInsights.Suggestions, item => item.Badge == "支出试算");

        Assert.Contains("预计 ", expenseTrial.Text);
        Assert.Contains("达成财务自由", expenseTrial.Text);
        Assert.DoesNotContain("提前", expenseTrial.Text);

        var returnOnly = CreateInput(cash: 0m, investment: 100_000m, expense: 2_000m, income: 2_000m, investmentReturn: 0m);
        var returnInsights = Build(returnOnly);
        var returnTrial = Assert.Single(returnInsights.Suggestions, item => item.Badge == "收益试算");

        Assert.Contains("预计 ", returnTrial.Text);
        Assert.Contains("达成财务自由", returnTrial.Text);
        Assert.DoesNotContain("提前", returnTrial.Text);
    }

    [Fact]
    public void Build_WithReachedGoal_ReturnsNoSuggestions()
    {
        var input = CreateInput(cash: 350_000m, expense: 1_000m);

        var insights = Build(input, activeMode: "standard", leanExpense: 2_000m, coastYear: 2051, savingsRate: 65m);

        Assert.Empty(insights.Suggestions);
    }

    [Fact]
    public void Build_RoundedHundredPercentWhenUnreached_StaysInSprintWithSuggestions()
    {
        var input = CreateInput(cash: 1_199_500m, expense: 4_000m, income: 8_000m);
        var projection = new CapitalProjectionCalculator().CalculateFire(input);

        var insights = Build(input, activeMode: "standard", leanExpense: 4_000m);

        Assert.Equal(100.0m, projection.ProgressPercent);
        Assert.NotEqual(CapitalProjectionStatus.Reached, projection.Status);
        Assert.Equal("冲刺期", insights.Stage);
        Assert.Contains("冲刺阶段", insights.Headline);
        Assert.NotEmpty(insights.Suggestions);
    }

    [Fact]
    public void Build_ExactHundredPercentOfRoundedTargetWhenUnreached_StaysInSprint()
    {
        var input = CreateInput(cash: 171_428.57m, expense: 1_000m, income: 4_000m, safeWithdrawalRatePercent: 7m);
        var projection = new CapitalProjectionCalculator().CalculateFire(input);

        var insights = Build(input, activeMode: "standard", leanExpense: 1_000m);

        Assert.Equal(171_428.57m, projection.TargetAmount);
        Assert.NotEqual(CapitalProjectionStatus.Reached, projection.Status);
        Assert.Equal("冲刺期", insights.Stage);
        Assert.DoesNotContain("已覆盖全部", insights.Headline);
    }

    [Fact]
    public void Build_UsesExactRatioForBaristaBoundaryAndAvoidsOverstatementAtFiftyPercent()
    {
        var justBelow = CreateInput(cash: 599_500m, expense: 4_000m, income: 8_000m);
        var justBelowProjection = new CapitalProjectionCalculator().CalculateFire(justBelow);
        var justBelowInsights = Build(justBelow, activeMode: "standard", leanExpense: 4_000m);

        Assert.Equal(50.0m, justBelowProjection.ProgressPercent);
        Assert.Equal("加速期", justBelowInsights.Stage);
        Assert.Contains("半退休", justBelowInsights.Headline);

        var exactHalf = CreateInput(cash: 600_000m, expense: 4_000m, income: 8_000m);
        var exactHalfInsights = Build(exactHalf, activeMode: "standard", leanExpense: 4_000m);

        Assert.Equal("半自由期", exactHalfInsights.Stage);
        Assert.Contains("半退休线", exactHalfInsights.Headline);
        Assert.DoesNotContain("超过", exactHalfInsights.Headline);

        var aboveHalf = CreateInput(cash: 600_001m, expense: 4_000m, income: 8_000m);
        var aboveHalfInsights = Build(aboveHalf, activeMode: "standard", leanExpense: 4_000m);

        Assert.Equal("半自由期", aboveHalfInsights.Stage);
        Assert.Contains("超过", aboveHalfInsights.Headline);
    }

    private static CapitalProjectionInput CreateInput(
        decimal cash = 0m,
        decimal investment = 0m,
        decimal expense = 1_000m,
        decimal income = 4_000m,
        decimal investmentReturn = 0m,
        decimal safeWithdrawalRatePercent = 4m)
    {
        return new CapitalProjectionInput(
            AsOf, cash, investment, 0m, null, income, expense, 0m, 0m, 0m, investmentReturn, 0m,
            FireMonthlyExpense: expense, SafeWithdrawalRatePercent: safeWithdrawalRatePercent);
    }

    private static FireInsightsDto Build(
        CapitalProjectionInput input,
        string activeMode = "lean",
        decimal? leanExpense = null,
        int coastYear = 2026,
        decimal savingsRate = 0m,
        IReadOnlyList<FireExpenseCategoryDto>? categories = null)
    {
        var calculator = new CapitalProjectionCalculator();
        var leanInput = input with { FireMonthlyExpense = leanExpense ?? input.FireMonthlyExpense };
        var standardProjection = calculator.CalculateFire(input);
        var leanProjection = calculator.CalculateFire(leanInput);
        var standard = ToMode(input, standardProjection);
        var lean = ToMode(leanInput, leanProjection);
        var active = activeMode == "lean" ? lean : standard;
        var activeInput = activeMode == "lean" ? leanInput : input;
        var activeProjection = activeMode == "lean" ? leanProjection : standardProjection;
        var coast = CapitalProjectionCalculator.CalculateCoast(activeInput, activeProjection, coastYear);
        var current = new CapitalCurrentDto(AsOf, input.Cash + input.Investment, input.Cash, input.Investment, 0m, false, null);
        var milestones = FireMilestoneBuilder.Build(current, [], activeMode, active, lean, coast, activeProjection);

        return FireInsightBuilder.Build(calculator, activeInput, current, activeMode, standard, lean, coast,
            savingsRate, Math.Round(current.Total * 0.04m / 12m, 2), categories ?? [], milestones);
    }

    private static FireModeDto ToMode(CapitalProjectionInput input, CapitalProjectionResult projection)
    {
        var expense = input.FireMonthlyExpense.GetValueOrDefault();
        return new FireModeDto(expense, "user", expense * 12m, projection.TargetAmount ?? 0m, 0m,
            projection.ProgressPercent, projection.Status, projection.EtaMonth, projection.MonthsRemaining);
    }
}
