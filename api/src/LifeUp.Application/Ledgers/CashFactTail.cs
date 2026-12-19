namespace LifeUp.Application.Ledgers;

public sealed record CashFactTail(DateOnly Date, long Sequence)
{
    public bool IsBefore(DateOnly date, long sequence)
    {
        return Date < date || (Date == date && Sequence < sequence);
    }
}
