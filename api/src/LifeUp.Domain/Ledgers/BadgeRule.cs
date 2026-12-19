namespace LifeUp.Domain.Ledgers;

public sealed record BadgeRule(Guid Id, string Name, string Icon, decimal Threshold, string Condition, int Months)
{
    public void Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Icon))
        {
            throw new ArgumentException("勋章需要有效的标识、名称和图标。");
        }

        if (Threshold <= 0 || decimal.Round(Threshold, 2) != Threshold)
        {
            throw new ArgumentException("门槛金额须大于零，最多保留两位小数。");
        }

        if (!(Condition == "first" && Months == 1 || Condition == "monthEnds" && Months >= 1))
        {
            throw new ArgumentException("勋章条件或连续月末数无效。");
        }
    }
}
