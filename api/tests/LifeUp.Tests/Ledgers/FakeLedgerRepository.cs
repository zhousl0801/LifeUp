using System.Reflection;
using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Tests.Ledgers;

internal sealed class FakeLedgerRepository : ILedgerRepository
{
    private readonly List<PriceObservation> _prices = new();
    private Dictionary<object, Dictionary<PropertyInfo, object?>> _saved = new();
    private readonly List<object> _savedObjects = new();
    private ProvidentFundAccount? _savedProvident;
    private GoldHolding? _savedGold;

    private readonly List<MutationReceipt> _receipts = new();

    private readonly List<LedgerEntry> _entries = new();
    private readonly List<EntryCategory> _categories = new();
    private readonly List<CashAdjustment> _adjustments = new();
    private readonly List<FundGroup> _fundGroups = new();
    private readonly List<FundPosition> _fundPositions = new();
    private readonly List<StockPosition> _stockPositions = new();
    private readonly List<AssetTransaction> _assetTransactions = new();

    public Ledger? Ledger { get; private set; }

    public CashAccount? CashAccount { get; private set; }

    public ProvidentFundAccount? ProvidentAccount { get; private set; }

    public GoldHolding? GoldHolding { get; private set; }

    public IReadOnlyList<MutationReceipt> MutationReceipts => _receipts;

    public int SaveCount { get; private set; }

    public int BatchReceiptLookupCount { get; private set; }

    public IReadOnlyList<LedgerEntry> Entries => _entries;

    public IReadOnlyList<EntryCategory> Categories => _categories;

    public IReadOnlyList<CashAdjustment> Adjustments => _adjustments;

    public IReadOnlyList<FundGroup> FundGroups => _fundGroups;

    public IReadOnlyList<FundPosition> FundPositions => _fundPositions;

    public IReadOnlyList<StockPosition> StockPositions => _stockPositions;

    public IReadOnlyList<AssetTransaction> AssetTransactions => _assetTransactions;

    public Task<IReadOnlyList<HistoryAuditDto>> GetHistoryAuditAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<HistoryAuditDto>>(_receipts.Where(receipt => receipt.LedgerId == ledgerId && receipt.Operation == "history.change")
            .OrderByDescending(receipt => receipt.CreatedAt).Take(100).Select(receipt => new HistoryAuditDto(receipt.RequestId, receipt.CreatedAt, receipt.BeforeJson)).ToList());
    }

    public Task<LedgerReplayData> GetReplayDataAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return Task.FromResult(new LedgerReplayData(Ledger!, _entries, _adjustments, _assetTransactions, _prices, _fundPositions, _stockPositions, ProvidentAccount, GoldHolding));
    }

    public Task<LedgerReplayData> GetReplayDataReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return GetReplayDataAsync(ledgerId, cancellationToken);
    }

    public async Task<CashFactTail?> GetLatestOtherCashFactAsync(
        Guid ledgerId, Guid entryId, DateOnly through, CancellationToken cancellationToken)
    {
        var data = await GetReplayDataAsync(ledgerId, cancellationToken);
        return BusinessFact.From(data)
            .Where(fact => fact.Id != entryId && !fact.IsReversed && fact.Date <= through
                && (fact.CashEffect != 0m || fact.Source == "adjustment"))
            .OrderByDescending(fact => fact.Date)
            .ThenByDescending(fact => fact.Sequence)
            .Select(fact => new CashFactTail(fact.Date, fact.Sequence))
            .FirstOrDefault();
    }

    public Task<IReadOnlyList<PriceObservation>> GetSupersededPricesAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<PriceObservation>>(_prices.Where(price => price.IsSuperseded).ToList());
    }

    public Task AddPriceObservationAsync(PriceObservation price, CancellationToken cancellationToken)
    {
        _prices.Add(price);
        return Task.CompletedTask;
    }

    public Task<PriceObservation?> GetLatestPriceObservationAsync(
        Guid ledgerId,
        AssetType assetType,
        Guid? positionId,
        CancellationToken cancellationToken)
    {
        var price = _prices
            .Where(item => item.LedgerId == ledgerId && item.AssetType == assetType
                && item.PositionId == positionId && !item.IsSuperseded)
            .OrderByDescending(item => item.EffectiveDate)
            .ThenByDescending(item => item.RevisionOrder)
            .FirstOrDefault();

        return Task.FromResult(price);
    }

    public void DiscardChanges()
    {
        foreach (var item in _saved)
        {
            foreach (var property in item.Value)
            {
                property.Key.SetValue(item.Key, property.Value);
            }
        }

        _entries.RemoveAll(item => !_savedObjects.Contains(item));
        _adjustments.RemoveAll(item => !_savedObjects.Contains(item));
        _assetTransactions.RemoveAll(item => !_savedObjects.Contains(item));
        _fundPositions.RemoveAll(item => !_savedObjects.Contains(item));
        _stockPositions.RemoveAll(item => !_savedObjects.Contains(item));
        _receipts.RemoveAll(item => !_savedObjects.Contains(item));
        _prices.RemoveAll(item => !_savedObjects.Contains(item));
        ProvidentAccount = _savedProvident;
        GoldHolding = _savedGold;
    }

    public Task<MutationReceipt?> FindMutationReceiptAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
    {
        return Task.FromResult(_receipts.SingleOrDefault(receipt => receipt.LedgerId == ledgerId && receipt.RequestId == requestId));
    }

    public Task<IReadOnlyList<MutationReceipt>> GetMutationReceiptsAsync(
        Guid ledgerId,
        string operation,
        IReadOnlyCollection<Guid> requestIds,
        CancellationToken cancellationToken)
    {
        BatchReceiptLookupCount++;

        if (requestIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<MutationReceipt>>([]);
        }

        IReadOnlyList<MutationReceipt> matches = _receipts
            .Where(receipt =>
                receipt.LedgerId == ledgerId
                && string.Equals(receipt.Operation, operation, StringComparison.Ordinal)
                && requestIds.Contains(receipt.RequestId))
            .ToList();

        return Task.FromResult(matches);
    }

    public Task AddMutationReceiptAsync(MutationReceipt receipt, CancellationToken cancellationToken)
    {
        _receipts.Add(receipt);
        return Task.CompletedTask;
    }

    public async Task<EntryTotals> GetEntryTotalsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var entries = await GetEntriesAsync(ledgerId, from, to, cancellationToken);
        return new EntryTotals(entries.Where(entry => entry.Kind == LedgerEntryKind.Income).Sum(entry => entry.Amount), entries.Where(entry => entry.Kind == LedgerEntryKind.Expense).Sum(entry => entry.Amount), entries.Count);
    }

    public async Task<EntryPage> GetEntryPageAsync(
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
        int? knownTotalCount = null)
    {
        var entries = await GetEntriesAsync(ledgerId, from, to, cancellationToken);
        var filtered = entries.Where(entry => kind is null || entry.Kind == kind)
            .Where(entry => string.IsNullOrWhiteSpace(category) || string.Equals(entry.Category, category.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(entry => string.IsNullOrWhiteSpace(search) || entry.Category.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) || (entry.Note?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        var ordered = string.Equals(sort, "amountDesc", StringComparison.OrdinalIgnoreCase)
            ? filtered.OrderByDescending(entry => entry.Amount).ThenByDescending(entry => entry.BusinessDate).ThenBy(entry => entry.Id)
            : filtered.OrderByDescending(entry => entry.BusinessDate).ThenByDescending(entry => entry.CreatedAt).ThenBy(entry => entry.Id);
        return new EntryPage(ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList(), knownTotalCount ?? filtered.Count);
    }

    public async Task<IReadOnlyList<EntryStatsRow>> GetEntryStatsRowsAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        DateOnly? previousFrom,
        DateOnly? previousTo,
        CancellationToken cancellationToken)
    {
        var entries = await GetEntriesAsync(ledgerId, from, to, cancellationToken);
        if (previousFrom is DateOnly start && previousTo is DateOnly end)
        {
            entries = entries.Concat(await GetEntriesAsync(ledgerId, start, end, cancellationToken)).ToList();
        }

        return entries.Select(entry =>
            new EntryStatsRow(entry.Id, entry.Kind, entry.BusinessDate, entry.Category, entry.Note, entry.Amount)).ToList();
    }

    public Task<IReadOnlyList<AssetTransaction>> GetAllAssetTransactionsAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<AssetTransaction>>(_assetTransactions.Where(transaction => transaction.LedgerId == ledgerId && !transaction.IsReversed).ToList());
    }

    public Task<bool> ExistsAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(Ledger is not null);
    }

    public Task<Ledger?> GetAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(Ledger);
    }

    public async Task<CashReadSnapshot?> GetCashReadSnapshotAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken cancellationToken)
    {
        var ledger = Ledger;
        if (ledger is null)
        {
            return null;
        }

        var account = ledger.CashAccount ?? throw new InvalidOperationException("账本缺少现金账户。");
        var entries = await GetEntriesAsync(ledger.Id, from, through, cancellationToken);
        var adjustments = await GetCashAdjustmentsAsync(ledger.Id, from, through, cancellationToken);
        var transactions = await GetAssetCashTransactionsAsync(ledger.Id, from, through, cancellationToken);

        return CashReadSnapshot.Create(ledger, account, entries, adjustments, transactions);
    }

    public Task<ProvidentReadSnapshot?> GetProvidentReadSnapshotAsync(
        DateOnly through,
        CancellationToken cancellationToken)
    {
        var ledger = Ledger;

        if (ledger is null)
        {
            return Task.FromResult<ProvidentReadSnapshot?>(null);
        }

        var transactions = _assetTransactions
            .Where(transaction => transaction.LedgerId == ledger.Id
                && transaction.AssetType == AssetType.ProvidentFund
                && !transaction.IsReversed
                && transaction.BusinessDate <= through)
            .ToList();
        var anchorIds = transactions.Select(transaction => transaction.RelatedCashAdjustmentId).OfType<Guid>().ToHashSet();
        var anchors = _adjustments.Where(adjustment => adjustment.LedgerId == ledger.Id && anchorIds.Contains(adjustment.Id)).ToList();

        return Task.FromResult<ProvidentReadSnapshot?>(new(ledger, ProvidentAccount, transactions, anchors));
    }

    public Task<Ledger?> GetForUpdateAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(Ledger);
    }

    public Task AddAsync(Ledger ledger, CashAccount cashAccount, CancellationToken cancellationToken)
    {
        Ledger = ledger;
        CashAccount = cashAccount;
        return Task.CompletedTask;
    }

    public Task<LedgerEntry?> GetEntryAsync(Guid entryId, CancellationToken cancellationToken)
    {
        return Task.FromResult(_entries.SingleOrDefault(entry => entry.Id == entryId));
    }

    public Task<LedgerEntry?> FindEntryByRequestIdAsync(
        Guid ledgerId,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_entries.SingleOrDefault(
            entry => entry.LedgerId == ledgerId && entry.RequestId == requestId));
    }

    public Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<LedgerEntry> entries = _entries
            .Where(entry =>
                entry.LedgerId == ledgerId
                && entry.Status == LedgerEntryStatus.Active
                && entry.BusinessDate >= from
                && entry.BusinessDate <= to)
            .OrderByDescending(entry => entry.BusinessDate)
            .ThenByDescending(entry => entry.CreatedAt)
            .ToList();

        return Task.FromResult(entries);
    }

    public Task AddEntryAsync(LedgerEntry entry, CancellationToken cancellationToken)
    {
        _entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<EntryCategory>> GetCategoriesAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<EntryCategory> categories = _categories
            .Where(category => category.LedgerId == ledgerId)
            .OrderBy(category => category.Kind)
            .ThenBy(category => category.SortOrder)
            .ThenBy(category => category.Name)
            .ToList();

        return Task.FromResult(categories);
    }

    public Task<IReadOnlyDictionary<(LedgerEntryKind Kind, string Category), int>> GetCategoryEntryCountsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<(LedgerEntryKind Kind, string Category), int> counts = _entries
            .Where(entry => entry.LedgerId == ledgerId)
            .GroupBy(entry => (entry.Kind, entry.Category))
            .ToDictionary(group => group.Key, group => group.Count());

        return Task.FromResult(counts);
    }

    public Task<int> CountCategoryEntriesAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string name,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_entries.Count(entry =>
            entry.LedgerId == ledgerId && entry.Kind == kind && entry.Category == name));
    }

    public Task<EntryCategory?> GetCategoryAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string name,
        CancellationToken cancellationToken)
    {
        var normalized = name.Trim();

        return Task.FromResult(_categories.SingleOrDefault(category =>
            category.LedgerId == ledgerId
            && category.Kind == kind
            && !category.IsGroup
            && string.Equals(category.Name, normalized, StringComparison.Ordinal)));
    }

    public Task<EntryCategory?> GetCategoryForUpdateAsync(
        Guid ledgerId,
        Guid categoryId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_categories.SingleOrDefault(category =>
            category.LedgerId == ledgerId && category.Id == categoryId));
    }

    public Task<EntryCategory?> GetCategoryBySystemKeyAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string systemKey,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_categories.SingleOrDefault(category =>
            category.LedgerId == ledgerId
            && category.Kind == kind
            && string.Equals(category.SystemKey, systemKey, StringComparison.Ordinal)));
    }

    public Task AddCategoryAsync(EntryCategory category, CancellationToken cancellationToken)
    {
        _categories.Add(category);
        return Task.CompletedTask;
    }

    public Task AddCategoriesAsync(IReadOnlyList<EntryCategory> categories, CancellationToken cancellationToken)
    {
        _categories.AddRange(categories);
        return Task.CompletedTask;
    }

    public void RemoveCategory(EntryCategory category)
    {
        _categories.Remove(category);
    }

    public Task SaveCategoryRenameAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string oldName,
        string newName,
        CancellationToken cancellationToken)
    {
        foreach (var entry in _entries.Where(entry =>
            entry.LedgerId == ledgerId && entry.Kind == kind && entry.Category == oldName))
        {
            entry.ApplyCategoryRename(newName);
        }

        return SaveChangesAsync(cancellationToken);
    }

    public Task<IReadOnlyList<CashAdjustment>> GetCashAdjustmentsAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<CashAdjustment> adjustments = _adjustments
            .Where(adjustment =>
                adjustment.LedgerId == ledgerId
                && !adjustment.IsReversed
                && adjustment.BusinessDate >= from
                && adjustment.BusinessDate <= to)
            .OrderByDescending(adjustment => adjustment.BusinessDate)
            .ThenByDescending(adjustment => adjustment.CreatedAt)
            .ToList();

        return Task.FromResult(adjustments);
    }

    public Task AddCashAdjustmentAsync(CashAdjustment adjustment, CancellationToken cancellationToken)
    {
        _adjustments.Add(adjustment);
        return Task.CompletedTask;
    }

    public Task<ProvidentFundAccount?> GetProvidentFundAccountAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(ProvidentAccount?.LedgerId == ledgerId ? ProvidentAccount : null);
    }

    public Task<ProvidentFundAccount?> GetProvidentFundAccountForUpdateAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(ProvidentAccount?.LedgerId == ledgerId ? ProvidentAccount : null);
    }

    public Task AddProvidentFundAccountAsync(
        ProvidentFundAccount account,
        CancellationToken cancellationToken)
    {
        ProvidentAccount = account;
        return Task.CompletedTask;
    }

    public Task<GoldHolding?> GetGoldHoldingAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return Task.FromResult(GoldHolding?.LedgerId == ledgerId ? GoldHolding : null);
    }

    public Task<GoldHolding?> GetGoldHoldingForUpdateAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(GoldHolding?.LedgerId == ledgerId ? GoldHolding : null);
    }

    public Task AddGoldHoldingAsync(GoldHolding holding, CancellationToken cancellationToken)
    {
        GoldHolding = holding;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StockPosition>> GetStockPositionsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<StockPosition> positions = _stockPositions
            .Where(position => position.LedgerId == ledgerId)
            .OrderBy(position => position.Market)
            .ThenBy(position => position.Code)
            .ThenBy(position => position.Id)
            .ToList();

        return Task.FromResult(positions);
    }

    public Task<StockPosition?> GetStockPositionForUpdateAsync(
        Guid ledgerId,
        Guid positionId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_stockPositions.SingleOrDefault(
            position => position.Id == positionId && position.LedgerId == ledgerId));
    }

    public Task<StockPosition?> FindStockPositionForUpdateAsync(
        Guid ledgerId,
        StockMarket market,
        string code,
        CancellationToken cancellationToken)
    {
        var normalized = code.Trim().ToUpperInvariant();

        return Task.FromResult(_stockPositions.SingleOrDefault(
            position => position.LedgerId == ledgerId
                && position.Market == market
                && position.Code == normalized));
    }

    public Task AddStockPositionAsync(StockPosition position, CancellationToken cancellationToken)
    {
        _stockPositions.Add(position);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FundGroup>> GetFundGroupsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<FundGroup> groups = _fundGroups
            .Where(group => group.LedgerId == ledgerId)
            .OrderBy(group => group.SortOrder)
            .ThenBy(group => group.Name)
            .ToList();

        return Task.FromResult(groups);
    }

    public Task<FundGroup?> GetFundGroupForUpdateAsync(
        Guid ledgerId,
        Guid groupId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_fundGroups.SingleOrDefault(group =>
            group.LedgerId == ledgerId && group.Id == groupId));
    }

    public Task AddFundGroupAsync(FundGroup group, CancellationToken cancellationToken)
    {
        _fundGroups.Add(group);
        return Task.CompletedTask;
    }

    public void RemoveFundGroup(FundGroup group)
    {
        _fundGroups.Remove(group);
    }

    public Task<IReadOnlyList<FundPosition>> GetFundPositionsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<FundPosition> positions = _fundPositions
            .Where(position => position.LedgerId == ledgerId)
            .OrderBy(position => position.Name)
            .ThenBy(position => position.Id)
            .ToList();

        return Task.FromResult(positions);
    }

    public Task<FundPosition?> GetFundPositionForUpdateAsync(
        Guid ledgerId,
        Guid positionId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_fundPositions.SingleOrDefault(
            position => position.Id == positionId && position.LedgerId == ledgerId));
    }

    public Task AddFundPositionAsync(FundPosition position, CancellationToken cancellationToken)
    {
        _fundPositions.Add(position);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AssetTransaction>> GetAssetTransactionsAsync(
        Guid ledgerId,
        AssetType assetType,
        DateOnly? from,
        DateOnly? to,
        int take,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<AssetTransaction> transactions = _assetTransactions
            .Where(transaction =>
                transaction.LedgerId == ledgerId
                && !transaction.IsReversed
                && transaction.AssetType == assetType
                && (from is null || transaction.BusinessDate >= from)
                && (to is null || transaction.BusinessDate <= to))
            .OrderByDescending(transaction => transaction.BusinessDate)
            .ThenByDescending(transaction => transaction.CreatedAt)
            .Take(take)
            .ToList();

        return Task.FromResult(transactions);
    }

    public Task<IReadOnlyList<AssetTransaction>> GetAssetCashTransactionsAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<AssetTransaction> transactions = _assetTransactions
            .Where(transaction =>
                transaction.LedgerId == ledgerId
                && !transaction.IsReversed
                && transaction.CashEffect != 0
                && transaction.BusinessDate >= from
                && transaction.BusinessDate <= to)
            .OrderByDescending(transaction => transaction.BusinessDate)
            .ThenByDescending(transaction => transaction.CreatedAt)
            .ToList();

        return Task.FromResult(transactions);
    }

    public Task AddAssetTransactionAsync(AssetTransaction transaction, CancellationToken cancellationToken)
    {
        _assetTransactions.Add(transaction);
        return Task.CompletedTask;
    }

    public Task<AssetTransaction?> GetAssetTransactionForUpdateAsync(
        Guid ledgerId,
        Guid transactionId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_assetTransactions.SingleOrDefault(
            transaction => transaction.LedgerId == ledgerId && transaction.Id == transactionId));
    }

    public Task<AssetTransaction?> FindAssetTransactionByRequestIdAsync(
        Guid ledgerId,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(_assetTransactions.SingleOrDefault(
            transaction => transaction.LedgerId == ledgerId && transaction.RequestId == requestId));
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        SaveCount++;
        _savedProvident = ProvidentAccount;
        _savedGold = GoldHolding;
        _savedObjects.Clear();
        _savedObjects.AddRange(_entries.Cast<object>()
            .Concat(_adjustments)
            .Concat(_assetTransactions)
            .Concat(_fundPositions)
            .Concat(_stockPositions)
            .Concat(_receipts)
            .Concat(_prices));
        _savedObjects.AddRange(new object?[] { Ledger, CashAccount, ProvidentAccount, GoldHolding }.OfType<object>());
        _saved = _savedObjects.Distinct().ToDictionary(item => item, item => item.GetType().GetProperties()
            .Where(property => property.SetMethod is not null && (property.PropertyType.IsValueType || property.PropertyType == typeof(string)))
            .ToDictionary(property => property, property => property.GetValue(item)));
        return Task.CompletedTask;
    }
}
