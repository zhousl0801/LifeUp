using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LifeUp.Application.Mutations;
using LifeUp.Application.History;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Ledgers;

public sealed class LedgerEntryService
{
    private readonly ILedgerRepository _ledgerRepository;
    private readonly BusinessDateProvider _businessDateProvider;

    public LedgerEntryService(ILedgerRepository ledgerRepository, BusinessDateProvider businessDateProvider)
    {
        _ledgerRepository = ledgerRepository;
        _businessDateProvider = businessDateProvider;
    }

    public async Task<EntryPeriodDto?> GetPeriodAsync(
        EntryPeriod period,
        DateOnly? anchor,
        LedgerEntryKind? kind,
        string? category,
        string? search,
        CancellationToken cancellationToken,
        int page = 1,
        int pageSize = 100,
        string? sort = null)
    {
        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        var anchorDate = anchor ?? _businessDateProvider.Today;
        var (from, to) = EntryPeriodRange.For(period, anchorDate);
        page = Math.Clamp(page, 1, 1_000_000);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var totals = await _ledgerRepository.GetEntryTotalsAsync(ledger.Id, from, to, cancellationToken);
        var hasFilters = kind is not null || !string.IsNullOrWhiteSpace(category) || !string.IsNullOrWhiteSpace(search);
        var entries = await _ledgerRepository.GetEntryPageAsync(
            ledger.Id,
            from,
            to,
            kind,
            category,
            search,
            page,
            pageSize,
            sort,
            cancellationToken,
            knownTotalCount: hasFilters ? null : totals.Count);

        return new EntryPeriodDto(period, from, to, totals.Income, totals.Expense, totals.Income - totals.Expense,
            entries.Items.Select(Map).ToList(), page, pageSize, entries.TotalCount);
    }

    public async Task<LedgerEntryDto?> GetEntryAsync(Guid entryId, CancellationToken cancellationToken)
    {
        var entry = await _ledgerRepository.GetEntryAsync(entryId, cancellationToken);

        return entry is null ? null : Map(entry);
    }

    public Task<HistoricalExpenseImportResult> ImportHistoricalExpensesAsync(
        HistoricalExpenseImportRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "entry.import-monthly-expenses",
            request.RequestId,
            request,
            () => ImportHistoricalExpensesCoreAsync(request.Rows, cancellationToken),
            result => result.Status == EntryOperationStatus.Success,
            result => result with { Skipped = result.Skipped + result.Added, Added = 0, AddedAmount = 0m },
            message => HistoricalExpenseImportResult.Failure(EntryOperationStatus.Conflict, message),
            message => HistoricalExpenseImportResult.Failure(EntryOperationStatus.Invalid, message),
            cancellationToken);
    }

    private async Task<HistoricalExpenseImportResult> ImportHistoricalExpensesCoreAsync(
        IReadOnlyList<HistoricalExpenseRow> rows,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return HistoricalExpenseImportResult.Failure(EntryOperationStatus.NotFound, "账本尚未初始化。");
        }

        if (rows is null || rows.Count is < 1 or > 1000)
        {
            return HistoricalExpenseImportResult.Failure(EntryOperationStatus.Invalid, "每批须包含 1 至 1000 条月度汇总。");
        }

        var today = _businessDateProvider.Today;
        var now = _businessDateProvider.UtcNow;
        var firstExcludedMonth = new DateOnly(2026, 11, 1);
        var seen = new HashSet<Guid>();
        var pending = new List<LedgerEntry>();
        var skipped = 0;
        var data = await _ledgerRepository.GetReplayDataAsync(ledger.Id, cancellationToken);
        var existingByRequest = data.Entries.ToDictionary(entry => entry.RequestId);
        var existingExpenseMonths = data.Entries
            .Where(entry => entry.Status == LedgerEntryStatus.Active && entry.Kind == LedgerEntryKind.Expense)
            .ToLookup(entry => (entry.BusinessDate.Year, entry.BusinessDate.Month, entry.Category));

        foreach (var row in rows)
        {
            if (row is null || row.Month.Day != 1 || row.Month >= firstExcludedMonth)
            {
                return HistoricalExpenseImportResult.Failure(
                    EntryOperationStatus.Invalid, "历史汇总须使用月初日期，且月份须早于 2026 年 11 月。");
            }

            const string note = "鲨鱼记账 · 历史月度汇总";
            var errors = LedgerEntry.Validate(LedgerEntryKind.Expense, row.Category, row.Amount, row.Month, today, note);

            if (errors.Count > 0)
            {
                return HistoricalExpenseImportResult.Failure(EntryOperationStatus.Invalid, string.Join(" ", errors));
            }

            var category = row.Category.Trim();
            var month = row.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var key = SHA256.HashData(Encoding.UTF8.GetBytes($"shark-monthly-expense/{month}/{category}"));
            var rowId = new Guid(key.AsSpan(0, 16));

            if (!seen.Add(rowId))
            {
                return HistoricalExpenseImportResult.Failure(EntryOperationStatus.Invalid, $"{month}「{category}」在本批次中重复。");
            }

            if (existingByRequest.TryGetValue(rowId, out var existing))
            {
                if (existing.Source != LedgerEntrySource.MonthlyImport || existing.Amount != row.Amount
                    || existing.BusinessDate != row.Month || existing.Category != category || existing.Kind != LedgerEntryKind.Expense)
                {
                    return HistoricalExpenseImportResult.Failure(EntryOperationStatus.Conflict, $"{month}「{category}」已导入且内容有变动。");
                }

                skipped++;
                continue;
            }

            if (existingExpenseMonths.Contains((row.Month.Year, row.Month.Month, category)))
            {
                return HistoricalExpenseImportResult.Failure(
                    EntryOperationStatus.Conflict, $"{month}「{category}」已有支出，请先核对是否重叠。");
            }

            pending.Add(LedgerEntry.Create(ledger.Id, LedgerEntryKind.Expense, category, row.Amount, row.Month,
                today, note, LedgerEntrySource.MonthlyImport, rowId, now));
        }

        foreach (var entry in pending)
        {
            entry.SetHistoryMetadata(ledger.AllocateFactSequence(), null);
            await _ledgerRepository.AddEntryAsync(entry, cancellationToken);
        }

        return new(EntryOperationStatus.Success, pending.Count, skipped, pending.Sum(entry => entry.Amount),
            ledger.CashAccount.Balance, []);
    }

    public Task<EntryOperationResult> CreateAsync(CreateLedgerEntryRequest request, CancellationToken cancellationToken)
    {
        return CreateAsync(request, LedgerEntrySource.Manual, cancellationToken);
    }

    public Task<EntryOperationResult> CreateAsync(
        CreateLedgerEntryRequest request,
        LedgerEntrySource source,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteWithLedgerAsync(
            "entry.create", request.RequestId, request,
            ledger => CreateCoreAsync(ledger, request, source, checkRejectionAsync: null, cancellationToken),
            result => result.Status is EntryOperationStatus.Success or EntryOperationStatus.Created,
            result => result with { Status = EntryOperationStatus.Success },
            EntryOperationResult.Conflict,
            message => EntryOperationResult.Invalid(new[] { message }),
            cancellationToken);
    }

    /// <summary>
    /// 在 MutationExecutor 的每次写入尝试（含并发冲突重试）内执行前置校验。
    /// 允许调用方指定专属操作名（如快捷指令 <c>quick-entry.create</c>），保持响应快照结构与 <c>entry.create</c> 一致，
    /// 仅用于需要事务内重查防重或区分来源收据的入口。
    /// </summary>
    internal async Task<(EntryOperationResult OperationResult, TRejection? Rejection)> CreateWithGuardAsync<TRejection>(
        CreateLedgerEntryRequest request,
        LedgerEntrySource source,
        string operation,
        Func<Ledger, CancellationToken, Task<TRejection?>> checkRejectionAsync,
        CancellationToken cancellationToken,
        object? fingerprintRequest = null)
        where TRejection : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(checkRejectionAsync);

        TRejection? rejection = null;
        var identityRequest = fingerprintRequest ?? request;
        var operationResult = await new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteWithLedgerAsync(
            operation,
            request.RequestId,
            identityRequest,
            async ledger =>
            {
                rejection = null;

                return await CreateCoreAsync(
                    ledger,
                    request,
                    source,
                    async (targetLedger, token) =>
                    {
                        var rejected = await checkRejectionAsync(targetLedger, token);
                        rejection = rejected;
                        return rejected is null
                            ? null
                            : EntryOperationResult.Conflict("前置校验未通过。");
                    },
                    cancellationToken);
            },
            result => result.Status is EntryOperationStatus.Success or EntryOperationStatus.Created,
            result => result with { Status = EntryOperationStatus.Success },
            message =>
            {
                rejection = null;
                return EntryOperationResult.Conflict(message);
            },
            message =>
            {
                rejection = null;
                return EntryOperationResult.Invalid([message]);
            },
            cancellationToken);

        return (operationResult, rejection);
    }

    private async Task<EntryOperationResult> CreateCoreAsync(
        Ledger? ledger,
        CreateLedgerEntryRequest request,
        LedgerEntrySource source,
        Func<Ledger, CancellationToken, Task<EntryOperationResult?>>? checkRejectionAsync,
        CancellationToken cancellationToken)
    {
        if (ledger is null)
        {
            return EntryOperationResult.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        var businessToday = _businessDateProvider.Today;
        var errors = LedgerEntry.Validate(
            request.Kind,
            request.Category,
            request.Amount,
            request.BusinessDate,
            businessToday,
            request.Note);

        if (request.RequestId == Guid.Empty)
        {
            errors.Add("请求标识无效。");
        }

        if (errors.Count > 0)
        {
            return EntryOperationResult.Invalid(errors);
        }

        var categoryError = await ValidateCategoryAsync(
            ledger.Id,
            request.Kind,
            request.Category,
            allowInactive: false,
            cancellationToken);

        if (categoryError is not null)
        {
            return EntryOperationResult.Invalid([categoryError]);
        }

        if (checkRejectionAsync is not null)
        {
            var rejected = await checkRejectionAsync(ledger, cancellationToken);

            if (rejected is not null)
            {
                return rejected;
            }
        }

        var openingDate = ledger.CashAccount.OpeningDate;
        EnsureCashCovers(ledger.CashAccount, request.BusinessDate);

        var now = _businessDateProvider.UtcNow;
        var entry = LedgerEntry.Create(
            ledger.Id,
            request.Kind,
            request.Category,
            request.Amount,
            request.BusinessDate,
            businessToday,
            request.Note,
            source,
            request.RequestId,
            now);

        entry.SetHistoryMetadata(ledger.AllocateFactSequence(), request.RelatedCashAdjustmentId);
        await _ledgerRepository.AddEntryAsync(entry, cancellationToken);
        await UpdateCashProjectionAsync(ledger, entry, null, openingDate, cancellationToken);


        return EntryOperationResult.Created(
            new EntryMutationResultDto(Map(entry), ledger.CashAccount.Balance));
    }

    public Task<EntryOperationResult> UpdateAsync(Guid entryId, UpdateLedgerEntryRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteWithLedgerAsync(
            "entry.update", request.RequestId, new { EntryId = entryId, Request = request },
            ledger => UpdateCoreAsync(ledger, entryId, request, cancellationToken),
            result => result.Status is EntryOperationStatus.Success or EntryOperationStatus.Created,
            result => result with { Status = EntryOperationStatus.Success },
            EntryOperationResult.Conflict,
            message => EntryOperationResult.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<EntryOperationResult> UpdateCoreAsync(
        Ledger? ledger,
        Guid entryId,
        UpdateLedgerEntryRequest request,
        CancellationToken cancellationToken)
    {
        if (ledger is null)
        {
            return EntryOperationResult.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        var entry = await _ledgerRepository.GetEntryForUpdateAsync(entryId, cancellationToken);

        if (entry is null || entry.LedgerId != ledger.Id)
        {
            return EntryOperationResult.NotFound("记录不存在。");
        }

        if (entry.Status != LedgerEntryStatus.Active)
        {
            return EntryOperationResult.Conflict("该记录已撤销，不能修改。");
        }

        var previous = BusinessFact.From(entry);
        var openingDate = ledger.CashAccount.OpeningDate;
        var businessToday = _businessDateProvider.Today;
        var errors = LedgerEntry.Validate(
            request.Kind,
            request.Category,
            request.Amount,
            request.BusinessDate,
            businessToday,
            request.Note);

        if (errors.Count > 0)
        {
            return EntryOperationResult.Invalid(errors);
        }

        var keepsCategory = entry.Kind == request.Kind
            && string.Equals(entry.Category, request.Category.Trim(), StringComparison.Ordinal);
        var categoryError = await ValidateCategoryAsync(
            ledger.Id,
            request.Kind,
            request.Category,
            allowInactive: keepsCategory,
            allowMissing: keepsCategory,
            cancellationToken);

        if (categoryError is not null)
        {
            return EntryOperationResult.Invalid([categoryError]);
        }

        if (entry.Source == LedgerEntrySource.MonthlyImport)
        {
            if (request.RelatedCashAdjustmentId is not null)
            {
                return EntryOperationResult.Invalid(["历史月度汇总不能关联现金核对记录。"]);
            }
        }
        else
        {
            EnsureCashCovers(ledger.CashAccount, request.BusinessDate);
        }

        var now = _businessDateProvider.UtcNow;

        entry.Update(
            request.Kind,
            request.Category,
            request.Amount,
            request.BusinessDate,
            businessToday,
            request.Note,
            now);
        entry.SetHistoryMetadata(entry.BusinessSequence, request.RelatedCashAdjustmentId);
        await UpdateCashProjectionAsync(ledger, entry, previous, openingDate, cancellationToken);

        return EntryOperationResult.Success(
            new EntryMutationResultDto(Map(entry), ledger.CashAccount.Balance));
    }

    public Task<EntryOperationResult> ReverseAsync(Guid entryId, ReverseLedgerEntryRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteWithLedgerAsync(
            "entry.reverse", request.RequestId, new { EntryId = entryId, Request = request },
            ledger => ReverseCoreAsync(ledger, entryId, request, cancellationToken),
            result => result.Status is EntryOperationStatus.Success or EntryOperationStatus.Created,
            result => result with { Status = EntryOperationStatus.Success },
            EntryOperationResult.Conflict,
            message => EntryOperationResult.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<EntryOperationResult> ReverseCoreAsync(
        Ledger? ledger,
        Guid entryId,
        ReverseLedgerEntryRequest request,
        CancellationToken cancellationToken)
    {
        if (ledger is null)
        {
            return EntryOperationResult.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        var entry = await _ledgerRepository.GetEntryForUpdateAsync(entryId, cancellationToken);

        if (entry is null || entry.LedgerId != ledger.Id)
        {
            return EntryOperationResult.NotFound("记录不存在。");
        }

        if (entry.Status != LedgerEntryStatus.Active)
        {
            return EntryOperationResult.Conflict("该记录已撤销。");
        }

        if (request.Reason?.Trim().Length > 200)
        {
            return EntryOperationResult.Invalid(new[] { "撤销原因不能超过 200 个字符。" });
        }

        var previous = BusinessFact.From(entry);
        var now = _businessDateProvider.UtcNow;

        entry.Reverse(request.Reason, now);
        await UpdateCashProjectionAsync(ledger, entry, previous, ledger.CashAccount.OpeningDate, cancellationToken);


        return EntryOperationResult.Success(
            new EntryMutationResultDto(Map(entry), ledger.CashAccount.Balance));
    }

    private async Task UpdateCashProjectionAsync(
        Ledger ledger, LedgerEntry entry, BusinessFact? previous, DateOnly? oldOpeningDate, CancellationToken cancellationToken)
    {
        if (await TryUpdateCashTailAsync(ledger, entry, previous, oldOpeningDate, cancellationToken))
        {
            return;
        }

        await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider)
            .RebuildAsync(ledger.Id, entry.Id, cancellationToken);
    }

    private async Task<bool> TryUpdateCashTailAsync(
        Ledger ledger, LedgerEntry entry, BusinessFact? previous, DateOnly? oldOpeningDate, CancellationToken cancellationToken)
    {
        var cash = ledger.CashAccount;
        var today = _businessDateProvider.Today;
        if (!cash.HistoryConfirmed || cash.OpeningBalance is null || cash.OpeningDate is not DateOnly openingDate
            || openingDate != oldOpeningDate || entry.CashEffect == 0m || entry.RelatedCashAdjustmentId is not null
            || entry.BusinessDate < ledger.StartDate || entry.BusinessDate < openingDate || entry.BusinessDate > today
            || (previous is not null && (previous.RelatedCashAdjustmentId is not null || previous.Date != cash.AsOfDate
                || previous.Date < ledger.StartDate || previous.Date < openingDate || previous.Date > today))
            || (previous is null && entry.BusinessDate < cash.AsOfDate))
        {
            return false;
        }

        // An anchor can reorder a linked fact on the same day, but never beyond the anchor itself.
        // The last stored date/sequence therefore bounds all effective cash fact positions.
        var latestOther = await _ledgerRepository.GetLatestOtherCashFactAsync(ledger.Id, entry.Id, today, cancellationToken);
        var previousCashDate = latestOther?.Date ?? openingDate;
        var reversed = entry.Status == LedgerEntryStatus.Reversed;
        if (cash.AsOfDate != (previous?.Date ?? previousCashDate)
            || (previous is not null && latestOther?.IsBefore(previous.Date, previous.Sequence) == false)
            || (!reversed && latestOther?.IsBefore(entry.BusinessDate, entry.BusinessSequence) == false))
        {
            return false;
        }

        var balance = cash.Balance - (previous?.CashEffect ?? 0m) + (reversed ? 0m : entry.CashEffect);
        if (balance < 0m || balance > CashAccount.MaximumBalance)
        {
            return false;
        }

        cash.RestoreProjection(balance, reversed ? previousCashDate : entry.BusinessDate, _businessDateProvider.UtcNow);
        return true;
    }

    private async Task<string?> ValidateCategoryAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string name,
        bool allowInactive,
        CancellationToken cancellationToken)
    {
        return await ValidateCategoryAsync(ledgerId, kind, name, allowInactive, false, cancellationToken);
    }

    private async Task<string?> ValidateCategoryAsync(
        Guid ledgerId,
        LedgerEntryKind kind,
        string name,
        bool allowInactive,
        bool allowMissing,
        CancellationToken cancellationToken)
    {
        EntryCategory? category;

        try
        {
            category = await _ledgerRepository.GetCategoryAsync(ledgerId, kind, name, cancellationToken);
        }
        catch (ArgumentException)
        {
            return "请选择有效分类。";
        }

        if (category is null)
        {
            return allowMissing ? null : "请选择有效分类。";
        }

        return !allowInactive && !category.IsActive ? "该分类已停用，请重新选择。" : null;
    }

    private static void EnsureCashCovers(CashAccount cashAccount, DateOnly businessDate)
    {
        if (cashAccount.OpeningDate is DateOnly openingDate && businessDate < openingDate)
        {
            cashAccount.SetOpening(
                cashAccount.OpeningBalance ?? cashAccount.Balance,
                businessDate);
        }
    }

    private static LedgerEntryDto Map(LedgerEntry entry)
    {
        return new LedgerEntryDto(
            entry.Id,
            entry.Kind,
            entry.Category,
            entry.Amount,
            entry.BusinessDate,
            entry.Note,
            entry.Source,
            entry.Status,
            entry.CreatedAt,
            entry.UpdatedAt,
            entry.ReversedAt,
            entry.ReversalReason,
            entry.RelatedCashAdjustmentId);
    }
}
