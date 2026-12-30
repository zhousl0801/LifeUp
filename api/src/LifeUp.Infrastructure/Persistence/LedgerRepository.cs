using System.Data;
using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace LifeUp.Infrastructure.Persistence;

public sealed class LedgerRepository : ILedgerRepository
{
    private const int MaxConcurrentReplayQueries = 3;

    private readonly AppDbContext _dbContext;
    private readonly ReplayDataCache _replayCache;

    public LedgerRepository(AppDbContext dbContext, ReplayDataCache? replayCache = null)
    {
        _dbContext = dbContext;
        _replayCache = replayCache ?? new ReplayDataCache();
    }

    public long CacheVersion => _replayCache.Version;

    public long ValuationCacheVersion => _replayCache.ValuationVersion;

    public async Task<IReadOnlyList<HistoryAuditDto>> GetHistoryAuditAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return await _dbContext.MutationReceipts.AsNoTracking().Where(receipt => receipt.LedgerId == ledgerId && receipt.Operation == "history.change")
            .OrderByDescending(receipt => receipt.CreatedAt).Take(100)
            .Select(receipt => new HistoryAuditDto(receipt.RequestId, receipt.CreatedAt, receipt.BeforeJson)).ToListAsync(cancellationToken);
    }

    public async Task<LedgerReplayData> GetReplayDataAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        var ledger = await _dbContext.Ledgers.Include(ledger => ledger.CashAccount).SingleAsync(ledger => ledger.Id == ledgerId, cancellationToken);
        await _dbContext.LedgerEntries.Where(entry => entry.LedgerId == ledgerId).LoadAsync(cancellationToken);
        await _dbContext.CashAdjustments.Where(adjustment => adjustment.LedgerId == ledgerId).LoadAsync(cancellationToken);
        await _dbContext.AssetTransactions.Where(transaction => transaction.LedgerId == ledgerId).LoadAsync(cancellationToken);
        await _dbContext.PriceObservations.Where(price => price.LedgerId == ledgerId).LoadAsync(cancellationToken);
        await _dbContext.FundPositions.Where(position => position.LedgerId == ledgerId).LoadAsync(cancellationToken);
        await _dbContext.StockPositions.Where(position => position.LedgerId == ledgerId).LoadAsync(cancellationToken);
        await _dbContext.ProvidentFundAccounts.Where(account => account.LedgerId == ledgerId).LoadAsync(cancellationToken);
        await _dbContext.GoldHoldings.Where(holding => holding.LedgerId == ledgerId).LoadAsync(cancellationToken);
        return new LedgerReplayData(ledger,
            _dbContext.LedgerEntries.Local.Where(entry => entry.LedgerId == ledgerId).ToList(),
            _dbContext.CashAdjustments.Local.Where(adjustment => adjustment.LedgerId == ledgerId).ToList(),
            _dbContext.AssetTransactions.Local.Where(transaction => transaction.LedgerId == ledgerId).ToList(),
            _dbContext.PriceObservations.Local.Where(price => price.LedgerId == ledgerId).ToList(),
            _dbContext.FundPositions.Local.Where(position => position.LedgerId == ledgerId).ToList(),
            _dbContext.StockPositions.Local.Where(position => position.LedgerId == ledgerId).ToList(),
            _dbContext.ProvidentFundAccounts.Local.SingleOrDefault(account => account.LedgerId == ledgerId),
            _dbContext.GoldHoldings.Local.SingleOrDefault(holding => holding.LedgerId == ledgerId));
    }

    public Task<LedgerReplayData> GetReplayDataReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return _replayCache.GetOrCreateAsync(
            ledgerId,
            token => LoadReplayDataReadOnlyAsync(ledgerId, token),
            cancellationToken);
    }

    private async Task<LedgerReplayData> LoadReplayDataReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        var ledger = await GetReadOnlyAsync(cancellationToken);
        if (ledger is null || ledger.Id != ledgerId)
        {
            throw new InvalidOperationException("账本不可用。");
        }

        // Independent no-tracking queries retain the EF mappings and overlap the network waits.
        // A context supplied with an explicit connection or transaction must keep using that session.
        var canReadConcurrently = _dbContext.Database.IsNpgsql()
            && _dbContext.Database.CurrentTransaction is null
            && System.Transactions.Transaction.Current is null
            && _dbContext.Database.GetDbConnection().State == ConnectionState.Closed
            && _dbContext.Options.Extensions.OfType<RelationalOptionsExtension>().Single().Connection is null;

        // 限制单次回放的并发查库数量，避免滚动部署或并发冷启动占满连接池。
        using var concurrencyGate = canReadConcurrently
            ? new SemaphoreSlim(MaxConcurrentReplayQueries, MaxConcurrentReplayQueries)
            : null;

        async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> query)
        {
            if (concurrencyGate is null)
            {
                return await query(_dbContext);
            }

            await concurrencyGate.WaitAsync(cancellationToken);

            try
            {
                await using var context = new AppDbContext(_dbContext.Options);
                return await query(context);
            }
            finally
            {
                concurrencyGate.Release();
            }
        }

        // Use one session at a time when the caller owns the connection.
        async Task<Task<T>> StartReadAsync<T>(Func<AppDbContext, Task<T>> query)
        {
            var task = ReadAsync(query);
            if (!canReadConcurrently)
            {
                await task;
            }

            return task;
        }

        var entries = await StartReadAsync(context => context.LedgerEntries.AsNoTracking()
            .Where(entry => entry.LedgerId == ledgerId).ToListAsync(cancellationToken));
        var adjustments = await StartReadAsync(context => context.CashAdjustments.AsNoTracking()
            .Where(adjustment => adjustment.LedgerId == ledgerId).ToListAsync(cancellationToken));
        var transactions = await StartReadAsync(context => context.AssetTransactions.AsNoTracking()
            .Where(transaction => transaction.LedgerId == ledgerId).ToListAsync(cancellationToken));
        var prices = await StartReadAsync(context => context.PriceObservations.AsNoTracking()
            .Where(price => price.LedgerId == ledgerId && !price.IsSuperseded).ToListAsync(cancellationToken));
        var positions = await StartReadAsync(context => context.FundPositions.AsNoTracking()
            .Where(position => position.LedgerId == ledgerId).ToListAsync(cancellationToken));
        var stocks = await StartReadAsync(context => context.StockPositions.AsNoTracking()
            .Where(position => position.LedgerId == ledgerId).ToListAsync(cancellationToken));
        var provident = await StartReadAsync(context => context.ProvidentFundAccounts.AsNoTracking()
            .SingleOrDefaultAsync(account => account.LedgerId == ledgerId, cancellationToken));
        var gold = await StartReadAsync(context => context.GoldHoldings.AsNoTracking()
            .SingleOrDefaultAsync(holding => holding.LedgerId == ledgerId, cancellationToken));

        await Task.WhenAll(entries, adjustments, transactions, prices, positions, stocks, provident, gold);
        return new LedgerReplayData(ledger, await entries, await adjustments, await transactions,
            await prices, await positions, await stocks, await provident, await gold);
    }

    public Task<IReadOnlyList<PriceObservation>> GetSupersededPricesAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return _replayCache.GetOrCreateAsync<IReadOnlyList<PriceObservation>>(
            ledgerId,
            async token => await _dbContext.PriceObservations.AsNoTracking()
                .Where(price => price.LedgerId == ledgerId && price.IsSuperseded)
                .ToListAsync(token),
            cancellationToken);
    }

    public Task<bool> HasLegacyRequestAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
    {
        return _dbContext.LedgerEntries.Where(entry => entry.LedgerId == ledgerId && entry.RequestId == requestId)
            .Select(entry => entry.Id)
            .Concat(_dbContext.AssetTransactions
                .Where(transaction => transaction.LedgerId == ledgerId && transaction.RequestId == requestId)
                .Select(transaction => transaction.Id))
            .AnyAsync(cancellationToken);
    }

    public Task<CashFactTail?> GetLatestOtherCashFactAsync(
        Guid ledgerId, Guid entryId, DateOnly through, CancellationToken cancellationToken)
    {
        var entries = _dbContext.LedgerEntries
            .Where(entry => entry.LedgerId == ledgerId && entry.Id != entryId
                && entry.Status == LedgerEntryStatus.Active && entry.Source != LedgerEntrySource.MonthlyImport
                && entry.BusinessDate <= through)
            .Select(entry => new { entry.BusinessDate, entry.BusinessSequence });
        var transactions = _dbContext.AssetTransactions
            .Where(transaction => transaction.LedgerId == ledgerId && !transaction.IsReversed
                && transaction.CashEffect != 0m && transaction.BusinessDate <= through)
            .Select(transaction => new { transaction.BusinessDate, transaction.BusinessSequence });
        var adjustments = _dbContext.CashAdjustments
            .Where(adjustment => adjustment.LedgerId == ledgerId && !adjustment.IsReversed
                && adjustment.BusinessDate <= through)
            .Select(adjustment => new { adjustment.BusinessDate, adjustment.BusinessSequence });

        return entries.Concat(transactions).Concat(adjustments)
            .OrderByDescending(fact => fact.BusinessDate)
            .ThenByDescending(fact => fact.BusinessSequence)
            .Select(fact => new CashFactTail(fact.BusinessDate, fact.BusinessSequence))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task AddPriceObservationAsync(PriceObservation price, CancellationToken cancellationToken)
    {
        await _dbContext.PriceObservations.AddAsync(price, cancellationToken);
    }

    public Task<PriceObservation?> GetLatestPriceObservationAsync(
        Guid ledgerId,
        AssetType assetType,
        Guid? positionId,
        CancellationToken cancellationToken)
    {
        return _dbContext.PriceObservations
            .AsNoTracking()
            .Where(price => price.LedgerId == ledgerId && price.AssetType == assetType
                && ((assetType == AssetType.Stock && price.StockPositionId == positionId)
                    || (assetType != AssetType.Stock && price.FundPositionId == positionId))
                && !price.IsSuperseded)
            .OrderByDescending(price => price.EffectiveDate)
            .ThenByDescending(price => price.RevisionOrder)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public void DiscardChanges() => _dbContext.ChangeTracker.Clear();

    public Task<MutationReceipt?> FindMutationReceiptAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken)
    {
        return _dbContext.MutationReceipts.AsNoTracking().SingleOrDefaultAsync(receipt => receipt.LedgerId == ledgerId && receipt.RequestId == requestId, cancellationToken);
    }

    public async Task<IReadOnlyList<MutationReceipt>> GetMutationReceiptsAsync(
        Guid ledgerId,
        string operation,
        IReadOnlyCollection<Guid> requestIds,
        CancellationToken cancellationToken)
    {
        if (requestIds.Count == 0)
        {
            return [];
        }

        return await _dbContext.MutationReceipts
            .AsNoTracking()
            .Where(receipt =>
                receipt.LedgerId == ledgerId
                && receipt.Operation == operation
                && requestIds.Contains(receipt.RequestId))
            .ToListAsync(cancellationToken);
    }

    public async Task AddMutationReceiptAsync(MutationReceipt receipt, CancellationToken cancellationToken)
    {
        await _dbContext.MutationReceipts.AddAsync(receipt, cancellationToken);
    }

    public async Task<EntryTotals> GetEntryTotalsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var groups = await _dbContext.LedgerEntries.AsNoTracking()
            .Where(entry => entry.LedgerId == ledgerId && entry.Status == LedgerEntryStatus.Active && entry.BusinessDate >= from && entry.BusinessDate <= to)
            .GroupBy(entry => entry.Kind)
            .Select(group => new { Kind = group.Key, Amount = group.Sum(entry => entry.Amount), Count = group.Count() })
            .ToListAsync(cancellationToken);

        return new EntryTotals(
            groups.Where(group => group.Kind == LedgerEntryKind.Income).Sum(group => group.Amount),
            groups.Where(group => group.Kind == LedgerEntryKind.Expense).Sum(group => group.Amount),
            groups.Sum(group => group.Count));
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
        var query = _dbContext.LedgerEntries.AsNoTracking()
            .Where(entry => entry.LedgerId == ledgerId && entry.Status == LedgerEntryStatus.Active && entry.BusinessDate >= from && entry.BusinessDate <= to);

        if (kind is not null)
        {
            query = query.Where(entry => entry.Kind == kind);
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var value = category.Trim().ToLower();
            query = query.Where(entry => entry.Category.ToLower() == value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var value = search.Trim().ToLower();
            query = query.Where(entry => entry.Category.ToLower().Contains(value) || (entry.Note != null && entry.Note.ToLower().Contains(value)));
        }

        var count = knownTotalCount ?? await query.CountAsync(cancellationToken);
        var ordered = string.Equals(sort, "amountDesc", StringComparison.OrdinalIgnoreCase)
            ? query.OrderByDescending(entry => entry.Amount).ThenByDescending(entry => entry.BusinessDate).ThenBy(entry => entry.Id)
            : query.OrderByDescending(entry => entry.BusinessDate).ThenByDescending(entry => entry.CreatedAt).ThenBy(entry => entry.Id);
        var entries = await ordered
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new EntryPage(entries, count);
    }

    public async Task<IReadOnlyList<AssetTransaction>> GetAllAssetTransactionsAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return await _dbContext.AssetTransactions.AsNoTracking().Where(transaction => transaction.LedgerId == ledgerId && !transaction.IsReversed).ToListAsync(cancellationToken);
    }

    public Task<bool> ExistsAsync(CancellationToken cancellationToken)
    {
        return _dbContext.Ledgers.AnyAsync(cancellationToken);
    }

    public Task<Ledger?> GetAsync(CancellationToken cancellationToken)
    {
        return _dbContext.Ledgers
            .AsNoTracking()
            .Include(ledger => ledger.CashAccount)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public Task<Ledger?> GetReadOnlyAsync(CancellationToken cancellationToken)
    {
        return _replayCache.GetOrCreateAsync<Ledger?>(Guid.Empty, GetAsync, cancellationToken);
    }

    public Task<IReadOnlyList<EntryCategory>> GetCategoriesReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return _replayCache.GetOrCreateAsync(
            ledgerId, token => GetCategoriesAsync(ledgerId, token), cancellationToken);
    }

    public Task<IReadOnlyList<FundGroup>> GetFundGroupsReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return _replayCache.GetOrCreateAsync(
            ledgerId, token => GetFundGroupsAsync(ledgerId, token), cancellationToken);
    }

    public Task<CashReadSnapshot?> GetCashReadSnapshotAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken cancellationToken)
    {
        return _dbContext.ReadSnapshotAsync(token => ReadCashSnapshotAsync(from, through, token), cancellationToken);
    }

    public Task<ProvidentReadSnapshot?> GetProvidentReadSnapshotAsync(
        DateOnly through,
        CancellationToken cancellationToken)
    {
        return _dbContext.ReadSnapshotAsync(token => ReadProvidentSnapshotAsync(through, token), cancellationToken);
    }

    private async Task<ProvidentReadSnapshot?> ReadProvidentSnapshotAsync(DateOnly through, CancellationToken cancellationToken)
    {
        var ledger = await GetAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        var account = await GetProvidentFundAccountAsync(ledger.Id, cancellationToken);
        var transactions = await _dbContext.AssetTransactions.AsNoTracking()
            .Where(transaction => transaction.LedgerId == ledger.Id
                && transaction.AssetType == AssetType.ProvidentFund
                && !transaction.IsReversed
                && transaction.BusinessDate <= through)
            .ToListAsync(cancellationToken);
        var anchorIds = transactions.Select(transaction => transaction.RelatedCashAdjustmentId)
            .OfType<Guid>()
            .Distinct()
            .ToArray();
        var anchors = anchorIds.Length == 0
            ? []
            : await _dbContext.CashAdjustments.AsNoTracking()
                .Where(adjustment => adjustment.LedgerId == ledger.Id && anchorIds.Contains(adjustment.Id))
                .ToListAsync(cancellationToken);

        return new ProvidentReadSnapshot(ledger, account, transactions, anchors);
    }

    private async Task<CashReadSnapshot?> ReadCashSnapshotAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken cancellationToken)
    {
        var ledger = await GetAsync(cancellationToken);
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

    public Task<Ledger?> GetForUpdateAsync(CancellationToken cancellationToken)
    {
        return _dbContext.Ledgers
            .Include(ledger => ledger.CashAccount)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task AddAsync(Ledger ledger, CashAccount cashAccount, CancellationToken cancellationToken)
    {
        await _dbContext.Ledgers.AddAsync(ledger, cancellationToken);
        await _dbContext.CashAccounts.AddAsync(cashAccount, cancellationToken);
    }

    public Task<LedgerEntry?> GetEntryAsync(Guid entryId, CancellationToken cancellationToken)
    {
        return _dbContext.LedgerEntries.SingleOrDefaultAsync(entry => entry.Id == entryId, cancellationToken);
    }

    public async Task<LedgerEntry?> GetEntryForUpdateAsync(Guid entryId, CancellationToken cancellationToken)
    {
        return await _dbContext.LedgerEntries.FindAsync([entryId], cancellationToken);
    }

    public Task<LedgerEntry?> FindEntryByRequestIdAsync(
        Guid ledgerId,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        return _dbContext.LedgerEntries
            .AsNoTracking()
            .SingleOrDefaultAsync(
                entry => entry.LedgerId == ledgerId && entry.RequestId == requestId,
                cancellationToken);
    }

    public async Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        return await _dbContext.LedgerEntries
            .AsNoTracking()
            .Where(entry =>
                entry.LedgerId == ledgerId
                && entry.Status == LedgerEntryStatus.Active
                && entry.BusinessDate >= from
                && entry.BusinessDate <= to)
            .OrderByDescending(entry => entry.BusinessDate)
            .ThenByDescending(entry => entry.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EntryStatsRow>> GetEntryStatsRowsAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        DateOnly? previousFrom,
        DateOnly? previousTo,
        CancellationToken cancellationToken)
    {
        var query = _dbContext.LedgerEntries.AsNoTracking()
            .Where(entry => entry.LedgerId == ledgerId && entry.Status == LedgerEntryStatus.Active);

        query = previousFrom is DateOnly start && previousTo is DateOnly end
            ? query.Where(entry => (entry.BusinessDate >= from && entry.BusinessDate <= to)
                || (entry.BusinessDate >= start && entry.BusinessDate <= end))
            : query.Where(entry => entry.BusinessDate >= from && entry.BusinessDate <= to);

        return await query
            .Select(entry => new EntryStatsRow(entry.Id, entry.Kind, entry.BusinessDate, entry.Category, entry.Note, entry.Amount))
            .ToListAsync(cancellationToken);
    }

    public async Task AddEntryAsync(LedgerEntry entry, CancellationToken cancellationToken)
    {
        await _dbContext.LedgerEntries.AddAsync(entry, cancellationToken);
    }

    public async Task<IReadOnlyList<EntryCategory>> GetCategoriesAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.EntryCategories
            .AsNoTracking()
            .Where(category => category.LedgerId == ledgerId)
            .OrderBy(category => category.Kind)
            .ThenBy(category => category.SortOrder)
            .ThenBy(category => category.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<(LedgerEntryKind Kind, string Category), int>> GetCategoryEntryCountsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.LedgerEntries
            .Where(entry => entry.LedgerId == ledgerId)
            .GroupBy(entry => new { entry.Kind, entry.Category })
            .Select(group => new { group.Key.Kind, group.Key.Category, Count = group.Count() })
            .ToDictionaryAsync(group => (group.Kind, group.Category), group => group.Count, cancellationToken);
    }

    public Task<int> CountCategoryEntriesAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string name,
        CancellationToken cancellationToken)
    {
        return _dbContext.LedgerEntries.CountAsync(
            entry => entry.LedgerId == ledgerId && entry.Kind == kind && entry.Category == name,
            cancellationToken);
    }

    public Task<EntryCategory?> GetCategoryAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string name,
        CancellationToken cancellationToken)
    {
        var normalized = EntryCategory.NormalizeName(name);

        return _dbContext.EntryCategories
            .AsNoTracking()
            .SingleOrDefaultAsync(
                category => category.LedgerId == ledgerId && category.Kind == kind && !category.IsGroup && category.Name == normalized,
                cancellationToken);
    }

    public Task<EntryCategory?> GetCategoryForUpdateAsync(
        Guid ledgerId,
        Guid categoryId,
        CancellationToken cancellationToken)
    {
        return _dbContext.EntryCategories
            .SingleOrDefaultAsync(
                category => category.LedgerId == ledgerId && category.Id == categoryId,
                cancellationToken);
    }

    public Task<EntryCategory?> GetCategoryBySystemKeyAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string systemKey,
        CancellationToken cancellationToken)
    {
        return _dbContext.EntryCategories
            .AsNoTracking()
            .SingleOrDefaultAsync(
                category => category.LedgerId == ledgerId
                    && category.Kind == kind
                    && category.SystemKey == systemKey,
                cancellationToken);
    }

    public async Task AddCategoryAsync(EntryCategory category, CancellationToken cancellationToken)
    {
        await _dbContext.EntryCategories.AddAsync(category, cancellationToken);
    }

    public async Task AddCategoriesAsync(IReadOnlyList<EntryCategory> categories, CancellationToken cancellationToken)
    {
        await _dbContext.EntryCategories.AddRangeAsync(categories, cancellationToken);
    }

    public void RemoveCategory(EntryCategory category)
    {
        _dbContext.EntryCategories.Remove(category);
    }

    public async Task SaveCategoryRenameAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string oldName,
        string newName,
        CancellationToken cancellationToken)
    {
        var normalized = EntryCategory.NormalizeName(newName);

        var entries = _dbContext.LedgerEntries
            .Where(entry => entry.LedgerId == ledgerId && entry.Kind == kind && entry.Category == oldName);

        if (_dbContext.Database.IsRelational())
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
            await entries.ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.Category, normalized), cancellationToken);
            await SaveChangesCoreAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _replayCache.InvalidateAll();
            return;
        }

        foreach (var entry in await entries.ToListAsync(cancellationToken))
        {
            entry.ApplyCategoryRename(normalized);
        }

        await SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CashAdjustment>> GetCashAdjustmentsAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        return await _dbContext.CashAdjustments
            .AsNoTracking()
            .Where(adjustment =>
                adjustment.LedgerId == ledgerId
                && !adjustment.IsReversed
                && adjustment.BusinessDate >= from
                && adjustment.BusinessDate <= to)
            .OrderByDescending(adjustment => adjustment.BusinessDate)
            .ThenByDescending(adjustment => adjustment.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task AddCashAdjustmentAsync(CashAdjustment adjustment, CancellationToken cancellationToken)
    {
        await _dbContext.CashAdjustments.AddAsync(adjustment, cancellationToken);
    }

    public Task<ProvidentFundAccount?> GetProvidentFundAccountAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return _dbContext.ProvidentFundAccounts
            .AsNoTracking()
            .SingleOrDefaultAsync(account => account.LedgerId == ledgerId, cancellationToken);
    }

    public Task<ProvidentFundAccount?> GetProvidentFundAccountForUpdateAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return _dbContext.ProvidentFundAccounts
            .SingleOrDefaultAsync(account => account.LedgerId == ledgerId, cancellationToken);
    }

    public async Task AddProvidentFundAccountAsync(
        ProvidentFundAccount account,
        CancellationToken cancellationToken)
    {
        await _dbContext.ProvidentFundAccounts.AddAsync(account, cancellationToken);
    }

    public Task<GoldHolding?> GetGoldHoldingAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return _dbContext.GoldHoldings
            .AsNoTracking()
            .SingleOrDefaultAsync(holding => holding.LedgerId == ledgerId, cancellationToken);
    }

    public Task<GoldHolding?> GetGoldHoldingForUpdateAsync(Guid ledgerId, CancellationToken cancellationToken)
    {
        return _dbContext.GoldHoldings
            .SingleOrDefaultAsync(holding => holding.LedgerId == ledgerId, cancellationToken);
    }

    public async Task AddGoldHoldingAsync(GoldHolding holding, CancellationToken cancellationToken)
    {
        await _dbContext.GoldHoldings.AddAsync(holding, cancellationToken);
    }

    public async Task<IReadOnlyList<StockPosition>> GetStockPositionsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.StockPositions
            .AsNoTracking()
            .Where(position => position.LedgerId == ledgerId)
            .OrderBy(position => position.Market)
            .ThenBy(position => position.Code)
            .ThenBy(position => position.Id)
            .ToListAsync(cancellationToken);
    }

    public Task<StockPosition?> GetStockPositionForUpdateAsync(
        Guid ledgerId,
        Guid positionId,
        CancellationToken cancellationToken)
    {
        return _dbContext.StockPositions
            .SingleOrDefaultAsync(
                position => position.Id == positionId && position.LedgerId == ledgerId,
                cancellationToken);
    }

    public Task<StockPosition?> FindStockPositionForUpdateAsync(
        Guid ledgerId,
        StockMarket market,
        string code,
        CancellationToken cancellationToken)
    {
        var normalized = code.Trim().ToUpperInvariant();

        return _dbContext.StockPositions
            .SingleOrDefaultAsync(
                position => position.LedgerId == ledgerId
                    && position.Market == market
                    && position.Code == normalized,
                cancellationToken);
    }

    public async Task AddStockPositionAsync(StockPosition position, CancellationToken cancellationToken)
    {
        await _dbContext.StockPositions.AddAsync(position, cancellationToken);
    }

    public async Task<IReadOnlyList<FundGroup>> GetFundGroupsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.FundGroups
            .AsNoTracking()
            .Where(group => group.LedgerId == ledgerId)
            .OrderBy(group => group.SortOrder)
            .ThenBy(group => group.Name)
            .ToListAsync(cancellationToken);
    }

    public Task<FundGroup?> GetFundGroupForUpdateAsync(
        Guid ledgerId,
        Guid groupId,
        CancellationToken cancellationToken)
    {
        return _dbContext.FundGroups
            .SingleOrDefaultAsync(
                group => group.Id == groupId && group.LedgerId == ledgerId,
                cancellationToken);
    }

    public async Task AddFundGroupAsync(FundGroup group, CancellationToken cancellationToken)
    {
        await _dbContext.FundGroups.AddAsync(group, cancellationToken);
    }

    public void RemoveFundGroup(FundGroup group)
    {
        _dbContext.FundGroups.Remove(group);
    }

    public async Task<IReadOnlyList<FundPosition>> GetFundPositionsAsync(
        Guid ledgerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.FundPositions
            .AsNoTracking()
            .Where(position => position.LedgerId == ledgerId)
            .OrderBy(position => position.Name)
            .ThenBy(position => position.Id)
            .ToListAsync(cancellationToken);
    }

    public Task<FundPosition?> GetFundPositionForUpdateAsync(
        Guid ledgerId,
        Guid positionId,
        CancellationToken cancellationToken)
    {
        return _dbContext.FundPositions
            .SingleOrDefaultAsync(
                position => position.Id == positionId && position.LedgerId == ledgerId,
                cancellationToken);
    }

    public async Task AddFundPositionAsync(FundPosition position, CancellationToken cancellationToken)
    {
        await _dbContext.FundPositions.AddAsync(position, cancellationToken);
    }

    public async Task<IReadOnlyList<AssetTransaction>> GetAssetTransactionsAsync(
        Guid ledgerId,
        AssetType assetType,
        DateOnly? from,
        DateOnly? to,
        int take,
        CancellationToken cancellationToken)
    {
        var query = _dbContext.AssetTransactions
            .AsNoTracking()
            .Where(transaction => transaction.LedgerId == ledgerId && !transaction.IsReversed && transaction.AssetType == assetType);

        if (from is not null)
        {
            query = query.Where(transaction => transaction.BusinessDate >= from);
        }

        if (to is not null)
        {
            query = query.Where(transaction => transaction.BusinessDate <= to);
        }

        return await query
            .OrderByDescending(transaction => transaction.BusinessDate)
            .ThenByDescending(transaction => transaction.CreatedAt)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AssetTransaction>> GetAssetCashTransactionsAsync(
        Guid ledgerId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        return await _dbContext.AssetTransactions
            .AsNoTracking()
            .Where(transaction =>
                transaction.LedgerId == ledgerId
                && !transaction.IsReversed
                && transaction.CashEffect != 0
                && transaction.BusinessDate >= from
                && transaction.BusinessDate <= to)
            .OrderByDescending(transaction => transaction.BusinessDate)
            .ThenByDescending(transaction => transaction.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task AddAssetTransactionAsync(
        AssetTransaction transaction,
        CancellationToken cancellationToken)
    {
        await _dbContext.AssetTransactions.AddAsync(transaction, cancellationToken);
    }

    public Task<AssetTransaction?> GetAssetTransactionForUpdateAsync(
        Guid ledgerId,
        Guid transactionId,
        CancellationToken cancellationToken)
    {
        return _dbContext.AssetTransactions
            .SingleOrDefaultAsync(
                transaction => transaction.Id == transactionId && transaction.LedgerId == ledgerId,
                cancellationToken);
    }

    public Task<AssetTransaction?> FindAssetTransactionByRequestIdAsync(
        Guid ledgerId,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        return _dbContext.AssetTransactions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                transaction => transaction.LedgerId == ledgerId && transaction.RequestId == requestId,
                cancellationToken);
    }

    public async Task SaveQuoteChangesAsync(CancellationToken cancellationToken)
    {
        // 同价也可能补齐昨收或产生其他变更，按实际写入字段判断，不能只看取价结果的 Updated。
        var onlySyncStatus = _dbContext.ChangeTracker.Entries()
            .Where(entry => entry.State != EntityState.Unchanged)
            .All(entry => entry.State == EntityState.Modified
                && entry.Entity is FundPosition or GoldHolding or StockPosition
                && entry.Properties.Where(property => property.IsModified)
                    .All(property => property.Metadata.Name is nameof(FundPosition.LastQuoteAttemptAt)
                        or nameof(FundPosition.LastQuoteSource)
                        or nameof(FundPosition.LastQuoteError)
                        or nameof(FundPosition.UpdatedAt)
                        or nameof(FundPosition.Version)));

        await SaveChangesCoreAsync(cancellationToken);
        _replayCache.Invalidate(valuationChanged: !onlySyncStatus);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        await SaveChangesCoreAsync(cancellationToken);
        _replayCache.InvalidateAll();
    }

    private async Task SaveChangesCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConcurrencyConflictException(exception);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConcurrencyConflictException(exception);
        }
    }
}
