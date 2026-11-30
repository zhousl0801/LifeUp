using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Ledgers;

/// <summary>
/// 公积金账户投影、有效事实及其现金核对锚点来自同一个读取快照。
/// </summary>
public sealed record ProvidentReadSnapshot(
    Ledger Ledger,
    ProvidentFundAccount? Account,
    IReadOnlyList<AssetTransaction> Transactions,
    IReadOnlyList<CashAdjustment> Anchors);
