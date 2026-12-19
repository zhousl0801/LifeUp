using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LifeUp.Tests.Persistence;

public sealed class CategoryPostgresTests
{
    private static readonly DateOnly Today = new(2026, 10, 21);
    private static readonly BusinessDateProvider Dates = new(new FixedTimeProvider(new(2026, 10, 21, 2, 0, 0, TimeSpan.Zero)));

    [PostgresFact]
    public async Task Delete_ConflictsIfEntryCommitsAfterHistoryCheck()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var category = await InitializeAsync(database);

        await using var deleteContext = database.CreateContext(new BeforeSave(async () =>
        {
            await using var entryContext = database.CreateContext();
            await BookDiningEntryAsync(entryContext);
        }));
        var result = await new CategoryService(new LedgerRepository(deleteContext), Dates)
            .DeleteAsync(category.Id, CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Conflict, result.Status);
        await using var readback = database.CreateContext();
        Assert.Equal(category.Name, (await readback.EntryCategories.SingleAsync(item => item.Id == category.Id)).Name);
        Assert.Equal(category.Name, (await readback.LedgerEntries.SingleAsync()).Category);
    }

    [PostgresFact]
    public async Task Delete_StillSeesHistoryWhileCategoryIsBeingRenamed()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var category = await InitializeAsync(database);
        await using (var entryContext = database.CreateContext())
        {
            await BookDiningEntryAsync(entryContext);
        }

        await using var renameContext = database.CreateContext(new BeforeSave(async () =>
        {
            await using var deleteContext = database.CreateContext();
            var deletion = await new CategoryService(new LedgerRepository(deleteContext), Dates)
                .DeleteAsync(category.Id, CancellationToken.None);
            Assert.Equal(CategoryOperationStatus.Conflict, deletion.Status);
            Assert.Equal("该分类下有 1 笔历史记录，不能直接删除，请改为停用。", Assert.Single(deletion.Errors));
        }));
        var rename = await new CategoryService(new LedgerRepository(renameContext), Dates)
            .UpdateAsync(category.Id, new("外食", true), CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Success, rename.Status);
        await using var readback = database.CreateContext();
        Assert.Equal("外食", (await readback.EntryCategories.SingleAsync(item => item.Id == category.Id)).Name);
        Assert.Equal("外食", (await readback.LedgerEntries.SingleAsync()).Category);
    }

    private static async Task<EntryCategoryDto> InitializeAsync(PostgresTestDatabase database)
    {
        await using var context = database.CreateContext();
        var repository = new LedgerRepository(context);
        await new LedgerService(repository, Dates).InitializeAsync(new(Today, 1000m), CancellationToken.None);
        var categories = await new CategoryService(repository, Dates).GetAsync(CancellationToken.None);
        return Assert.Single(categories!, item => item.Name == "餐饮");
    }

    private static async Task BookDiningEntryAsync(AppDbContext context)
    {
        var entry = await new LedgerEntryService(new LedgerRepository(context), Dates).CreateAsync(
            new(LedgerEntryKind.Expense, "餐饮", 35.60m, Today, null, Guid.NewGuid()), CancellationToken.None);
        Assert.Equal(EntryOperationStatus.Created, entry.Status);
    }

    private sealed class BeforeSave(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}
