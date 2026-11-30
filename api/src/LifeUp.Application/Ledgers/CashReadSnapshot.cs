using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Ledgers;

/// <summary>
/// 同一读快照中的现金投影与指定日期区间内的现金事实。
/// </summary>
public sealed record CashReadSnapshot(
    Guid LedgerId,
    DateOnly LedgerStartDate,
    decimal Balance,
    DateOnly AsOfDate,
    int Version,
    DateOnly? OpeningDate,
    bool HasConfirmedOpening,
    IReadOnlyList<LedgerEntry> Entries,
    IReadOnlyList<CashAdjustment> Adjustments,
    IReadOnlyList<AssetTransaction> AssetTransactions)
{
    public static CashReadSnapshot Create(
        Ledger ledger,
        CashAccount account,
        IReadOnlyList<LedgerEntry> entries,
        IReadOnlyList<CashAdjustment> adjustments,
        IReadOnlyList<AssetTransaction> assetTransactions)
    {
        return new CashReadSnapshot(
            ledger.Id,
            ledger.StartDate,
            account.Balance,
            account.AsOfDate,
            account.Version,
            account.OpeningDate,
            account.HistoryConfirmed && account.OpeningBalance is not null && account.OpeningDate is not null,
            entries,
            adjustments,
            assetTransactions);
    }
}
