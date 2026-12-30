using LifeUp.Application.History;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Ledgers;

public interface ILedgerRepository
{
    long CacheVersion => 0;

    // 仅供不展示行情同步状态、持仓版本或更新时间的估值查询使用。
    long ValuationCacheVersion => CacheVersion;

    Task<IReadOnlyList<HistoryAuditDto>> GetHistoryAuditAsync(Guid ledgerId, CancellationToken cancellationToken);

    Task<LedgerReplayData> GetReplayDataAsync(Guid ledgerId, CancellationToken cancellationToken);

    Task<LedgerReplayData> GetReplayDataReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken);

    Task<IReadOnlyList<PriceObservation>> GetSupersededPricesAsync(Guid ledgerId, CancellationToken cancellationToken);

    async Task<bool> HasLegacyRequestAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
        => await FindEntryByRequestIdAsync(ledgerId, requestId, cancellationToken) is not null
            || await FindAssetTransactionByRequestIdAsync(ledgerId, requestId, cancellationToken) is not null;

    Task<CashFactTail?> GetLatestOtherCashFactAsync(
        Guid ledgerId, Guid entryId, DateOnly through, CancellationToken cancellationToken);

    Task AddPriceObservationAsync(PriceObservation price, CancellationToken cancellationToken);

    Task<PriceObservation?> GetLatestPriceObservationAsync(
        Guid ledgerId,
        AssetType assetType,
        Guid? positionId,
        CancellationToken cancellationToken);

    void DiscardChanges();

    Task<MutationReceipt?> FindMutationReceiptAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken);

    Task<IReadOnlyList<MutationReceipt>> GetMutationReceiptsAsync(
        Guid ledgerId,
        string operation,
        IReadOnlyCollection<Guid> requestIds,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<MutationReceipt>>([]);

    Task AddMutationReceiptAsync(MutationReceipt receipt, CancellationToken cancellationToken);

    Task<EntryTotals> GetEntryTotalsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    Task<EntryPage> GetEntryPageAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        LedgerEntryKind? kind,
        string? category,
        string? search,
        int page,
        int pageSize,
        string? sort = null,
        CancellationToken cancellationToken = default,
        int? knownTotalCount = null);

    Task<IReadOnlyList<EntryStatsRow>> GetEntryStatsRowsAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        DateOnly? previousFrom,
        DateOnly? previousTo,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AssetTransaction>> GetAllAssetTransactionsAsync(Guid ledgerId, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(CancellationToken cancellationToken);

    Task<Ledger?> GetAsync(CancellationToken cancellationToken);

    Task<Ledger?> GetReadOnlyAsync(CancellationToken cancellationToken) => GetAsync(cancellationToken);

    Task<IReadOnlyList<EntryCategory>> GetCategoriesReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken)
        => GetCategoriesAsync(ledgerId, cancellationToken);

    Task<IReadOnlyList<FundGroup>> GetFundGroupsReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken)
        => GetFundGroupsAsync(ledgerId, cancellationToken);

    Task<CashReadSnapshot?> GetCashReadSnapshotAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken cancellationToken);

    Task<ProvidentReadSnapshot?> GetProvidentReadSnapshotAsync(
        DateOnly through,
        CancellationToken cancellationToken);

    Task<Ledger?> GetForUpdateAsync(CancellationToken cancellationToken);

    Task AddAsync(Ledger ledger, CashAccount cashAccount, CancellationToken cancellationToken);

    Task<LedgerEntry?> GetEntryAsync(Guid entryId, CancellationToken cancellationToken);

    Task<LedgerEntry?> GetEntryForUpdateAsync(Guid entryId, CancellationToken cancellationToken)
        => GetEntryAsync(entryId, cancellationToken);

    Task<LedgerEntry?> FindEntryByRequestIdAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken);

    Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken);

    Task AddEntryAsync(LedgerEntry entry, CancellationToken cancellationToken);

    Task<IReadOnlyList<EntryCategory>> GetCategoriesAsync(
        Guid ledgerId,
        CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<(LedgerEntryKind Kind, string Category), int>> GetCategoryEntryCountsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken);

    Task<int> CountCategoryEntriesAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string name,
        CancellationToken cancellationToken);

    Task<EntryCategory?> GetCategoryAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string name,
        CancellationToken cancellationToken);

    Task<EntryCategory?> GetCategoryForUpdateAsync(
        Guid ledgerId,
        Guid categoryId,
        CancellationToken cancellationToken);

    Task<EntryCategory?> GetCategoryBySystemKeyAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string systemKey,
        CancellationToken cancellationToken);

    Task AddCategoryAsync(EntryCategory category, CancellationToken cancellationToken);

    Task AddCategoriesAsync(IReadOnlyList<EntryCategory> categories, CancellationToken cancellationToken);

    void RemoveCategory(EntryCategory category);

    Task SaveCategoryRenameAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string oldName,
        string newName,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<CashAdjustment>> GetCashAdjustmentsAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken);

    Task AddCashAdjustmentAsync(CashAdjustment adjustment, CancellationToken cancellationToken);

    Task<ProvidentFundAccount?> GetProvidentFundAccountAsync(
        Guid ledgerId,
        CancellationToken cancellationToken);

    Task<ProvidentFundAccount?> GetProvidentFundAccountForUpdateAsync(
        Guid ledgerId,
        CancellationToken cancellationToken);

    Task AddProvidentFundAccountAsync(
        ProvidentFundAccount account,
        CancellationToken cancellationToken);

    Task<GoldHolding?> GetGoldHoldingAsync(Guid ledgerId, CancellationToken cancellationToken);

    Task<GoldHolding?> GetGoldHoldingForUpdateAsync(Guid ledgerId, CancellationToken cancellationToken);

    Task AddGoldHoldingAsync(GoldHolding holding, CancellationToken cancellationToken);

    Task<IReadOnlyList<StockPosition>> GetStockPositionsAsync(Guid ledgerId, CancellationToken cancellationToken);

    Task<StockPosition?> GetStockPositionForUpdateAsync(Guid ledgerId, Guid positionId, CancellationToken cancellationToken);

    Task<StockPosition?> FindStockPositionForUpdateAsync(Guid ledgerId, StockMarket market, string code, CancellationToken cancellationToken);

    Task AddStockPositionAsync(StockPosition position, CancellationToken cancellationToken);

    Task<IReadOnlyList<FundGroup>> GetFundGroupsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken);

    Task<FundGroup?> GetFundGroupForUpdateAsync(
        Guid ledgerId,
        Guid groupId,
        CancellationToken cancellationToken);

    Task AddFundGroupAsync(FundGroup group, CancellationToken cancellationToken);

    void RemoveFundGroup(FundGroup group);

    Task<IReadOnlyList<FundPosition>> GetFundPositionsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken);

    Task<FundPosition?> GetFundPositionForUpdateAsync(
        Guid ledgerId,
        Guid positionId,
        CancellationToken cancellationToken);

    Task AddFundPositionAsync(FundPosition position, CancellationToken cancellationToken);

    Task<IReadOnlyList<AssetTransaction>> GetAssetTransactionsAsync(
        Guid ledgerId,
        AssetType assetType,
        DateOnly? from,
        DateOnly? to,
        int take,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AssetTransaction>> GetAssetCashTransactionsAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken);

    Task AddAssetTransactionAsync(AssetTransaction transaction, CancellationToken cancellationToken);

    Task<AssetTransaction?> GetAssetTransactionForUpdateAsync(
        Guid ledgerId,
        Guid transactionId,
        CancellationToken cancellationToken);

    Task<AssetTransaction?> FindAssetTransactionByRequestIdAsync(
        Guid ledgerId,
        Guid requestId,
        CancellationToken cancellationToken);

    Task SaveQuoteChangesAsync(CancellationToken cancellationToken) => SaveChangesAsync(cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
