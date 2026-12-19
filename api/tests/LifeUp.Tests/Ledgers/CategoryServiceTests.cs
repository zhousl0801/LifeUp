using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;
using LifeUp.Tests.Ledgers;

namespace LifeUp.Tests.Ledgers;

public sealed class CategoryServiceTests
{
    private static readonly DateOnly Today = new(2026, 10, 21);
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Initialize_SeedsDefaultCategories()
    {
        var context = await CreateAsync();

        var categories = await context.Categories.GetAsync(CancellationToken.None);

        Assert.NotNull(categories);
        Assert.Equal(15, categories.Count(category => !category.IsGroup && category.Kind == LedgerEntryKind.Expense));
        Assert.Equal(3, categories.Count(category => !category.IsGroup && category.Kind == LedgerEntryKind.Income));
        var necessary = Assert.Single(categories, category => category.IsGroup && category.Name == "必要");
        Assert.Contains(categories, category => category.Name == "餐饮" && category.ParentId == necessary.Id);
        Assert.Contains(categories, category => category.Kind == LedgerEntryKind.Income
            && category.Name == "工资"
            && category.SystemKey == "salary");
    }

    [Fact]
    public async Task Create_AppendsCategoryAndRejectsDuplicate()
    {
        var context = await CreateAsync();

        var categories = (await context.Categories.GetAsync(CancellationToken.None))!;
        var flexible = Assert.Single(categories, category => category.IsGroup && category.Name == "弹性");
        var lastOrder = categories.Where(category => category.ParentId == flexible.Id).Max(category => category.SortOrder);
        var created = await context.Categories.CreateAsync(
            new CreateCategoryRequest(LedgerEntryKind.Expense, "咖啡", flexible.Id),
            CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Created, created.Status);
        Assert.NotNull(created.Category);
        Assert.Equal("咖啡", created.Category.Name);
        Assert.Equal(flexible.Id, created.Category.ParentId);
        Assert.Equal(lastOrder + 1, created.Category.SortOrder);

        var duplicate = await context.Categories.CreateAsync(
            new CreateCategoryRequest(LedgerEntryKind.Expense, "餐饮"),
            CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Conflict, duplicate.Status);
    }

    [Fact]
    public async Task Rename_UpdatesExistingEntriesWithoutChangingKind()
    {
        var context = await CreateAsync();
        var entry = await context.Entries.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 35.60m, Today, "午餐", Guid.NewGuid()),
            CancellationToken.None);
        var category = (await context.Categories.GetAsync(CancellationToken.None))!
            .Single(item => item.Kind == LedgerEntryKind.Expense && item.Name == "餐饮");

        var renamed = await context.Categories.UpdateAsync(
            category.Id,
            new UpdateCategoryRequest("外食", true),
            CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Success, renamed.Status);
        Assert.Equal("外食", renamed.Category!.Name);
        Assert.Equal(LedgerEntryKind.Expense, renamed.Category.Kind);
        var updated = Assert.Single(context.Repository.Entries);
        Assert.Equal(entry.Result!.Entry.Id, updated.Id);
        Assert.Equal("外食", updated.Category);
        Assert.Equal(LedgerEntryKind.Expense, updated.Kind);
    }

    [Fact]
    public async Task DisabledCategory_RejectsNewEntriesButKeepsExistingOnes()
    {
        var context = await CreateAsync();
        var entry = await context.Entries.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 35.60m, Today, "午餐", Guid.NewGuid()),
            CancellationToken.None);
        var category = (await context.Categories.GetAsync(CancellationToken.None))!
            .Single(item => item.Kind == LedgerEntryKind.Expense && item.Name == "餐饮");

        await context.Categories.UpdateAsync(
            category.Id,
            new UpdateCategoryRequest("餐饮", false),
            CancellationToken.None);

        var rejected = await context.Entries.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 10m, Today, null, Guid.NewGuid()),
            CancellationToken.None);
        var updated = await context.Entries.UpdateAsync(
            entry.Result!.Entry.Id,
            new UpdateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 50m, Today, "晚餐", Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(EntryOperationStatus.Invalid, rejected.Status);
        Assert.Contains(rejected.Errors, error => error.Contains("已停用"));
        Assert.Equal(EntryOperationStatus.Success, updated.Status);
        Assert.Single(context.Repository.Entries);
    }

    [Fact]
    public async Task SalaryCategory_CannotBeDisabled()
    {
        var context = await CreateAsync();
        var salary = (await context.Categories.GetAsync(CancellationToken.None))!
            .Single(item => item.SystemKey == "salary");

        var result = await context.Categories.UpdateAsync(
            salary.Id,
            new UpdateCategoryRequest(salary.Name, false),
            CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Invalid, result.Status);
        Assert.Contains(result.Errors, error => error.Contains("不能停用"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_RemovesUnusedLeaf(bool isActive)
    {
        var context = await CreateAsync();
        var category = (await context.Categories.GetAsync(CancellationToken.None))!
            .Single(item => item.Name == "餐饮");
        if (!isActive)
        {
            await context.Categories.UpdateAsync(category.Id, new(category.Name, false), CancellationToken.None);
        }

        var result = await context.Categories.DeleteAsync(category.Id, CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Success, result.Status);
        var remaining = (await context.Categories.GetAsync(CancellationToken.None))!;
        Assert.DoesNotContain(remaining, item => item.Id == category.Id);
        Assert.Contains(remaining, item => item.Id == category.ParentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_RejectsActiveOrReversedHistory(bool reverseEntry)
    {
        var context = await CreateAsync();
        var entry = await context.Entries.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 35.60m, Today, "午餐", Guid.NewGuid()),
            CancellationToken.None);
        if (reverseEntry)
        {
            var reversal = await context.Entries.ReverseAsync(
                entry.Result!.Entry.Id, new("测试撤销", Guid.NewGuid()), CancellationToken.None);
            Assert.Equal(EntryOperationStatus.Success, reversal.Status);
        }

        var category = (await context.Categories.GetAsync(CancellationToken.None))!
            .Single(item => item.Kind == LedgerEntryKind.Expense && item.Name == "餐饮");
        var result = await context.Categories.DeleteAsync(category.Id, CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Conflict, result.Status);
        Assert.Equal("该分类下有 1 笔历史记录，不能直接删除，请改为停用。", Assert.Single(result.Errors));
        Assert.True((await context.Categories.GetAsync(CancellationToken.None))!.Single(item => item.Id == category.Id).IsActive);
        Assert.Equal(reverseEntry ? LedgerEntryStatus.Reversed : LedgerEntryStatus.Active,
            Assert.Single(context.Repository.Entries).Status);
    }

    [Fact]
    public async Task Delete_RejectsGroupAndLastActiveLeafOfItsKind()
    {
        var context = await CreateAsync();
        var categories = (await context.Categories.GetAsync(CancellationToken.None))!;
        var dining = categories.Single(item => item.Name == "餐饮");
        foreach (var category in categories.Where(item => item.Kind == dining.Kind && !item.IsGroup && item.Id != dining.Id))
        {
            var disabled = await context.Categories.UpdateAsync(category.Id, new(category.Name, false), CancellationToken.None);
            Assert.Equal(CategoryOperationStatus.Success, disabled.Status);
        }

        var group = await context.Categories.DeleteAsync(dining.ParentId!.Value, CancellationToken.None);
        var leaf = await context.Categories.DeleteAsync(dining.Id, CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Invalid, group.Status);
        Assert.Equal("一级分类暂不支持删除，请改为停用。", Assert.Single(group.Errors));
        Assert.Equal(CategoryOperationStatus.Invalid, leaf.Status);
        Assert.Equal("至少保留一个启用中的分类。", Assert.Single(leaf.Errors));
    }

    [Fact]
    public async Task SalaryCategory_CannotBeDeleted()
    {
        var context = await CreateAsync();
        var salary = (await context.Categories.GetAsync(CancellationToken.None))!
            .Single(item => item.SystemKey == "salary");

        var result = await context.Categories.DeleteAsync(salary.Id, CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Invalid, result.Status);
        Assert.Contains(result.Errors, error => error.Contains("不能删除"));
    }

    [Fact]
    public async Task Reorder_UpdatesSiblingSortOrderOnly()
    {
        var context = await CreateAsync();
        var categories = (await context.Categories.GetAsync(CancellationToken.None))!;
        var necessary = Assert.Single(categories, category => category.IsGroup && category.Name == "必要");
        var expense = categories.Where(category => category.ParentId == necessary.Id).ToList();
        var otherOrders = categories.Where(category => category.ParentId != necessary.Id)
            .ToDictionary(category => category.Id, category => category.SortOrder);
        var reversed = expense.Select(category => category.Id).Reverse().ToList();

        var result = await context.Categories.ReorderAsync(
            new ReorderCategoriesRequest(LedgerEntryKind.Expense, reversed, necessary.Id),
            CancellationToken.None);

        Assert.Equal(CategoryOperationStatus.Success, result.Status);
        var after = (await context.Categories.GetAsync(CancellationToken.None))!;
        Assert.All(after.Where(category => category.ParentId != necessary.Id),
            category => Assert.Equal(otherOrders[category.Id], category.SortOrder));
        var reordered = after.Where(category => category.ParentId == necessary.Id)
            .OrderBy(category => category.SortOrder)
            .Select(category => category.Id)
            .ToList();
        Assert.Equal(reversed, reordered);
    }

    [Fact]
    public async Task Group_RejectsDirectBookingCrossKindChildAndArchivingWithActiveChildren()
    {
        var context = await CreateAsync();
        var categories = (await context.Categories.GetAsync(CancellationToken.None))!;
        var necessary = Assert.Single(categories, category => category.IsGroup && category.Name == "必要");
        var direct = await context.Entries.CreateAsync(
            new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "必要", 10m, Today, null, Guid.NewGuid()),
            CancellationToken.None);
        var crossKind = await context.Categories.CreateAsync(
            new CreateCategoryRequest(LedgerEntryKind.Income, "测试", necessary.Id),
            CancellationToken.None);
        var archive = await context.Categories.UpdateAsync(
            necessary.Id, new UpdateCategoryRequest(necessary.Name, false), CancellationToken.None);

        Assert.Equal(EntryOperationStatus.Invalid, direct.Status);
        Assert.Equal(CategoryOperationStatus.Invalid, crossKind.Status);
        Assert.Equal(CategoryOperationStatus.Invalid, archive.Status);
        Assert.Empty(context.Repository.Entries);
    }

    private static async Task<TestContext> CreateAsync()
    {
        var repository = new FakeLedgerRepository();
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        await new LedgerService(repository, dates).InitializeAsync(
            new InitializeLedgerRequest(new DateOnly(2026, 10, 1), 10000m),
            CancellationToken.None);

        return new TestContext(
            repository,
            new CategoryService(repository, dates),
            new LedgerEntryService(repository, dates));
    }

    private sealed record TestContext(
        FakeLedgerRepository Repository,
        CategoryService Categories,
        LedgerEntryService Entries);
}
