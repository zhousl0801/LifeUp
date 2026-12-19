using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Ledgers;

public sealed class CategoryService
{
    private const string SalaryCategoryKey = "salary";

    // 对应前端随应用发布的 Noto Emoji 资源。
    private static readonly HashSet<string> s_iconKeys = new(StringComparer.Ordinal)
    {
        "1f331", "1f34e", "1f35c", "1f370", "1f37b", "1f37c",
        "1f37d", "1f381", "1f382", "1f393", "1f3ab", "1f3ac",
        "1f3ae", "1f3af", "1f3b5", "1f3c6", "1f3e0", "1f3e5",
        "1f3e6", "1f3e8", "1f3f7", "1f43e", "1f455", "1f45c",
        "1f45f", "1f484", "1f48a", "1f48e", "1f490", "1f4a1",
        "1f4a7", "1f4b0", "1f4b3", "1f4b5", "1f4bb", "1f4bc",
        "1f4c1", "1f4c8", "1f4da", "1f4e6", "1f4f1", "1f4f6",
        "1f4f7", "1f511", "1f527", "1f5d3", "1f687", "1f68c",
        "1f695", "1f697", "1f6b2", "1f6cb", "1f6cd", "1f6d2",
        "1f6e1", "1f916", "1f9b7", "1f9cb", "1f9e0", "1f9e7",
        "1f9f3", "1f9f4", "1f9f9", "1f9fe", "2615", "26fd",
        "2708", "2728"
    };

    private readonly ILedgerRepository _ledgerRepository;
    private readonly BusinessDateProvider _dates;

    public CategoryService(ILedgerRepository ledgerRepository, BusinessDateProvider dates)
    {
        _ledgerRepository = ledgerRepository;
        _dates = dates;
    }

    public async Task<IReadOnlyList<EntryCategoryDto>?> GetAsync(CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        var categories = await _ledgerRepository.GetCategoriesAsync(ledger.Id, cancellationToken);

        var entryCounts = await _ledgerRepository.GetCategoryEntryCountsAsync(ledger.Id, cancellationToken);

        return categories
            .Select(category => Map(category, category.IsGroup ? 0 : entryCounts.GetValueOrDefault((category.Kind, category.Name))))
            .ToList();
    }

    public async Task<CategoryOperationResult> CreateAsync(
        CreateCategoryRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetAsync(cancellationToken);

        if (ledger is null)
        {
            return CategoryOperationResult.NotFound("账本尚未初始化。");
        }

        if (request.IconKey is not null && !s_iconKeys.Contains(request.IconKey))
        {
            return CategoryOperationResult.Invalid(["请选择有效的分类图标。"]);
        }

        string name;

        try
        {
            name = EntryCategory.NormalizeName(request.Name);
        }
        catch (ArgumentException exception)
        {
            return CategoryOperationResult.Invalid([exception.Message]);
        }

        var categories = await _ledgerRepository.GetCategoriesAsync(ledger.Id, cancellationToken);

        var parent = request.IsGroup ? null : categories.FirstOrDefault(category =>
            category.IsGroup && category.Kind == request.Kind && category.IsActive
            && (request.ParentId is null || request.ParentId == category.Id));
        if ((request.IsGroup && request.ParentId is not null) || (!request.IsGroup && parent is null))
        {
            return CategoryOperationResult.Invalid(["请选择同类型且启用的一级分类。"]);
        }

        if (categories.Any(category => category.Kind == request.Kind && category.IsGroup == request.IsGroup
            && string.Equals(category.Name, name, StringComparison.Ordinal)))
        {
            return CategoryOperationResult.Conflict("同类型下已存在同名分类。");
        }

        var sortOrder = categories
            .Where(category => category.Kind == request.Kind && category.IsGroup == request.IsGroup && category.ParentId == parent?.Id)
            .Select(category => category.SortOrder)
            .DefaultIfEmpty(-1)
            .Max() + 1;
        var now = _dates.UtcNow;
        if (parent is not null && !await TouchParentAsync(ledger.Id, parent.Id, now, cancellationToken))
        {
            return CategoryOperationResult.Conflict("一级分类已变化，请刷新后重试。");
        }

        var created = EntryCategory.Create(ledger.Id, request.Kind, name, sortOrder, null, now, parent?.Id, request.IsGroup);
        if (request.IconKey is not null)
        {
            created.SetIcon(request.IconKey, now);
        }

        await _ledgerRepository.AddCategoryAsync(created, cancellationToken);

        try
        {
            await _ledgerRepository.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return CategoryOperationResult.Conflict("分类已变化，请刷新后重试。");
        }

        return CategoryOperationResult.Created(Map(created));
    }

    public async Task<CategoryOperationResult> UpdateAsync(
        Guid categoryId,
        UpdateCategoryRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return CategoryOperationResult.NotFound("账本尚未初始化。");
        }

        var category = await _ledgerRepository.GetCategoryForUpdateAsync(ledger.Id, categoryId, cancellationToken);

        if (category is null)
        {
            return CategoryOperationResult.NotFound("分类不存在。");
        }

        if (request.IconKey is not null && !s_iconKeys.Contains(request.IconKey))
        {
            return CategoryOperationResult.Invalid(["请选择有效的分类图标。"]);
        }

        string name;

        try
        {
            name = EntryCategory.NormalizeName(request.Name);
        }
        catch (ArgumentException exception)
        {
            return CategoryOperationResult.Invalid([exception.Message]);
        }

        if (!request.IsActive && category.SystemKey == SalaryCategoryKey)
        {
            return CategoryOperationResult.Invalid(["工资分类由自动记账使用，不能停用。"]);
        }

        var categories = await _ledgerRepository.GetCategoriesAsync(ledger.Id, cancellationToken);

        if (categories.Any(other => other.Id != category.Id
            && other.Kind == category.Kind && other.IsGroup == category.IsGroup
            && string.Equals(other.Name, name, StringComparison.Ordinal)))
        {
            return CategoryOperationResult.Conflict("同类型下已存在同名分类。");
        }

        if (category.IsGroup && (request.ParentId is not null
            || (!request.IsActive && categories.Any(child => child.ParentId == category.Id && child.IsActive))))
        {
            return CategoryOperationResult.Invalid(["请先移动或停用该分组下仍启用的二级分类。"]);
        }

        var parentId = request.ParentId ?? category.ParentId;
        if (!category.IsGroup && (request.IsActive || request.ParentId is not null)
            && !categories.Any(parent => parent.Id == parentId && parent.IsGroup && parent.IsActive && parent.Kind == category.Kind))
        {
            return CategoryOperationResult.Invalid(["请选择同类型且启用的一级分类。"]);
        }

        var previousName = category.Name;
        var isRenamingLeaf = !category.IsGroup && !string.Equals(previousName, name, StringComparison.Ordinal);
        var isChangingLeafAvailability = !category.IsGroup && category.IsActive != request.IsActive;
        var entryCount = category.IsGroup
            ? 0
            : await _ledgerRepository.CountCategoryEntriesAsync(ledger.Id, category.Kind, previousName, cancellationToken);
        var now = _dates.UtcNow;
        if (!category.IsGroup && request.IsActive && parentId is Guid activeParent
            && !await TouchParentAsync(ledger.Id, activeParent, now, cancellationToken))
        {
            return CategoryOperationResult.Conflict("一级分类已变化，请刷新后重试。");
        }

        if (!category.IsGroup && parentId is Guid target && target != category.ParentId)
        {
            category.MoveTo(target, now);
            var order = categories.Where(child => child.ParentId == target).Select(child => child.SortOrder).DefaultIfEmpty(-1).Max();
            category.SetSortOrder(order + 1, now);
        }

        category.SetActive(request.IsActive, now);
        if (request.IconKey is not null)
        {
            category.SetIcon(request.IconKey, now);
        }

        if (!string.Equals(previousName, name, StringComparison.Ordinal))
        {
            category.Rename(name, now);
        }

        if (isRenamingLeaf || isChangingLeafAvailability)
        {
            ledger.Touch(now);
        }

        try
        {
            if (isRenamingLeaf)
            {
                await _ledgerRepository.SaveCategoryRenameAsync(ledger.Id, category.Kind, previousName, name, cancellationToken);
            }
            else
            {
                await _ledgerRepository.SaveChangesAsync(cancellationToken);
            }
        }
        catch (ConcurrencyConflictException)
        {
            _ledgerRepository.DiscardChanges();
            return CategoryOperationResult.Conflict("分类已变化，请刷新后重试。");
        }

        return CategoryOperationResult.Success(Map(category, entryCount));
    }

    public async Task<CategoryOperationResult> DeleteAsync(
        Guid categoryId,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return CategoryOperationResult.NotFound("账本尚未初始化。");
        }

        var category = await _ledgerRepository.GetCategoryForUpdateAsync(ledger.Id, categoryId, cancellationToken);

        if (category is null)
        {
            return CategoryOperationResult.NotFound("分类不存在。");
        }

        if (category.IsGroup)
        {
            return CategoryOperationResult.Invalid(["一级分类暂不支持删除，请改为停用。"]);
        }

        if (category.SystemKey == SalaryCategoryKey)
        {
            return CategoryOperationResult.Invalid(["工资分类由自动记账使用，不能删除。"]);
        }

        if (category.IsActive)
        {
            var categories = await _ledgerRepository.GetCategoriesAsync(ledger.Id, cancellationToken);
            if (!categories.Any(other => other.Id != category.Id && other.Kind == category.Kind && !other.IsGroup && other.IsActive))
            {
                return CategoryOperationResult.Invalid(["至少保留一个启用中的分类。"]);
            }
        }

        var entryCount = await _ledgerRepository.CountCategoryEntriesAsync(ledger.Id, category.Kind, category.Name, cancellationToken);
        if (entryCount > 0)
        {
            return CategoryOperationResult.Conflict($"该分类下有 {entryCount} 笔历史记录，不能直接删除，请改为停用。");
        }

        // 记账写入也会更新账本版本，避免零笔查询之后的并发记账留下缺少分类的记录。
        ledger.Touch(_dates.UtcNow);
        _ledgerRepository.RemoveCategory(category);

        try
        {
            await _ledgerRepository.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            _ledgerRepository.DiscardChanges();
            return CategoryOperationResult.Conflict("分类已变化，请刷新后重试。");
        }

        return CategoryOperationResult.Success();
    }

    public async Task<CategoryOperationResult> ReorderAsync(
        ReorderCategoriesRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetAsync(cancellationToken);

        if (ledger is null)
        {
            return CategoryOperationResult.NotFound("账本尚未初始化。");
        }

        var allCategories = await _ledgerRepository.GetCategoriesAsync(ledger.Id, cancellationToken);
        var parent = allCategories.FirstOrDefault(category => category.Id == request.ParentId);
        if (request.ParentId is not null && (request.IsGroup || parent is not { IsGroup: true } || parent.Kind != request.Kind))
        {
            return CategoryOperationResult.Invalid(["排序范围不是有效的一级分类。"]);
        }

        var categories = allCategories
            .Where(category => category.Kind == request.Kind && category.IsGroup == request.IsGroup
                && (request.ParentId is null || category.ParentId == request.ParentId))
            .ToDictionary(category => category.Id);

        if (request.MovingId is Guid movingId)
        {
            var moving = allCategories.FirstOrDefault(category => category.Id == movingId);
            if (parent is not { IsActive: true } || moving is null || moving.IsGroup || moving.Kind != request.Kind
                || request.SourceParentId is null)
            {
                return CategoryOperationResult.Invalid(["请选择同类型且启用的一级分类。"]);
            }

            if (moving.ParentId != request.SourceParentId && moving.ParentId != parent.Id)
            {
                return CategoryOperationResult.Conflict("分类归属已变化，请刷新后重试。");
            }

            categories.TryAdd(moving.Id, moving);
        }

        if (request.Ids.Count != categories.Count
            || request.Ids.Distinct().Count() != categories.Count
            || request.Ids.Any(id => !categories.ContainsKey(id)))
        {
            return CategoryOperationResult.Invalid(["排序必须包含目标范围内的全部分类且不能重复。"]);
        }

        var now = _dates.UtcNow;
        if (parent is not null)
        {
            // 与同组新增、移动和停用共享一级分类的并发版本。
            var trackedParent = await _ledgerRepository.GetCategoryForUpdateAsync(ledger.Id, parent.Id, cancellationToken);
            if (trackedParent is null || trackedParent.Version != parent.Version)
            {
                return CategoryOperationResult.Conflict("一级分类已变化，请刷新后重试。");
            }

            trackedParent.SetActive(parent.IsActive, now);
        }

        for (var index = 0; index < request.Ids.Count; index++)
        {
            var snapshot = categories[request.Ids[index]];
            var tracked = await _ledgerRepository.GetCategoryForUpdateAsync(ledger.Id, snapshot.Id, cancellationToken);
            if (tracked is null || tracked.Version != snapshot.Version)
            {
                return CategoryOperationResult.Conflict("分类已变化，请刷新后重试。");
            }

            if (tracked.Id == request.MovingId && parent is not null && tracked.ParentId != parent.Id)
            {
                tracked.MoveTo(parent.Id, now);
            }

            tracked.SetSortOrder(index, now);
        }

        try
        {
            await _ledgerRepository.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return CategoryOperationResult.Conflict("分类已变化，请刷新后重试。");
        }

        return CategoryOperationResult.Success();
    }

    private async Task<bool> TouchParentAsync(Guid ledgerId, Guid parentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var parent = await _ledgerRepository.GetCategoryForUpdateAsync(ledgerId, parentId, cancellationToken);
        if (parent is not { IsGroup: true, IsActive: true })
        {
            return false;
        }

        parent.SetActive(true, now);
        return true;
    }

    private static EntryCategoryDto Map(EntryCategory category, int entryCount = 0)
    {
        return new EntryCategoryDto(
            category.Id,
            category.Kind,
            category.Name,
            category.SortOrder,
            category.IsActive,
            category.SystemKey,
            category.ParentId,
            category.IsGroup,
            category.IconKey,
            entryCount);
    }
}
