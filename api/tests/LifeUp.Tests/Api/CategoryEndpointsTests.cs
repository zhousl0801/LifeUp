using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Tests.Api;

public sealed class CategoryEndpointsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
    [Fact]
    public async Task GetCategories_AfterInitialization_ReturnsDefaults()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await InitializeAsync(client);

        var response = await client.GetAsync("/api/ledger/categories");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var categories = await response.Content.ReadFromJsonAsync<List<EntryCategoryDto>>(JsonOptions);
        Assert.NotNull(categories);
        Assert.Equal(18, categories.Count(category => !category.IsGroup));
        Assert.Equal(6, categories.Count(category => category.IsGroup));
        Assert.Contains(categories, category => category.SystemKey == "salary");
    }

    [Fact]
    public async Task RenameCategory_UpdatesExistingEntries()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await InitializeAsync(client);
        var categories = await client.GetFromJsonAsync<List<EntryCategoryDto>>("/api/ledger/categories", JsonOptions);
        var dining = categories!.Single(category => category.Kind == LedgerEntryKind.Expense && category.Name == "餐饮");
        var create = await client.PostAsJsonAsync("/api/ledger/entries", new
        {
            kind = "expense",
            category = "餐饮",
            amount = 35.60m,
            businessDate = "2026-10-01",
            note = "午餐",
            requestId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        var rename = await client.PutAsJsonAsync($"/api/ledger/categories/{dining.Id}", new
        {
            name = "外食",
            isActive = true
        });

        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var period = await client.GetFromJsonAsync<EntryPeriodDto>("/api/ledger/entries?period=month&anchor=2026-10-01", JsonOptions);
        Assert.NotNull(period);
        Assert.Equal("外食", Assert.Single(period.Entries).Category);
    }

    [Fact]
    public async Task DeleteCategory_CountsHistoryAndRemovesOnlyUnusedLeaves()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await InitializeAsync(client);
        var create = await client.PostAsJsonAsync("/api/ledger/entries", new
        {
            kind = "expense", category = "餐饮", amount = 35.60m, businessDate = "2026-10-01", requestId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        var categories = (await client.GetFromJsonAsync<JsonElement[]>("/api/ledger/categories"))!;
        var dining = categories.Single(category => category.GetProperty("name").GetString() == "餐饮");
        var shopping = categories.Single(category => category.GetProperty("name").GetString() == "购物");
        Assert.Equal(1, dining.GetProperty("entryCount").GetInt32());
        Assert.Equal(0, shopping.GetProperty("entryCount").GetInt32());

        var diningId = dining.GetProperty("id").GetGuid();
        var shoppingId = shopping.GetProperty("id").GetGuid();
        var rejected = await client.DeleteAsync($"/api/ledger/categories/{diningId}");
        var removed = await client.DeleteAsync($"/api/ledger/categories/{shoppingId}");

        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("该分类下有 1 笔历史记录，不能直接删除，请改为停用。", problem.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var remaining = (await client.GetFromJsonAsync<List<EntryCategoryDto>>("/api/ledger/categories", JsonOptions))!;
        Assert.DoesNotContain(remaining, category => category.Id == shoppingId);
        Assert.True(Assert.Single(remaining, category => category.Id == diningId).IsActive);
    }

    [Fact]
    public async Task GetStats_ReturnsPointsAndCategoryRanking()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await InitializeAsync(client);
        await client.PostAsJsonAsync("/api/ledger/entries", new
        {
            kind = "expense",
            category = "购物",
            amount = 120m,
            businessDate = "2026-10-03",
            note = (string?)null,
            requestId = Guid.NewGuid()
        });

        var response = await client.GetAsync("/api/ledger/entries/stats?period=month&anchor=2026-10-03");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stats = await response.Content.ReadFromJsonAsync<EntryStatsDto>(JsonOptions);
        Assert.NotNull(stats);
        Assert.Equal(120m, stats.Expense);
        Assert.NotEmpty(stats.Points);
        var category = Assert.Single(stats.ExpenseCategories);
        Assert.Equal("购物", category.Category);
        Assert.Equal(100m, category.Share);
    }

    [Fact]
    public async Task MovingDining_ReclassifiesHistoryWithoutChangingTotals()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await InitializeAsync(client);
        var categories = await client.GetFromJsonAsync<JsonElement[]>("/api/ledger/categories", JsonOptions);
        var dining = categories!.Single(category => category.GetProperty("name").GetString() == "餐饮");
        var necessary = categories!.Single(category => category.GetProperty("name").GetString() == "必要");
        var flexible = categories!.Single(category => category.GetProperty("name").GetString() == "弹性");
        Assert.Equal(necessary.GetProperty("id").GetGuid(), dining.GetProperty("parentId").GetGuid());

        var create = await client.PostAsJsonAsync("/api/ledger/entries", new
        {
            kind = "expense", category = "餐饮", amount = 35.60m, businessDate = "2026-10-01", requestId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        var change = await client.PutAsJsonAsync($"/api/ledger/categories/{dining.GetProperty("id").GetGuid()}", new
        {
            name = "餐饮", isActive = true, parentId = flexible.GetProperty("id").GetGuid()
        });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);

        var stats = await client.GetFromJsonAsync<JsonElement>("/api/ledger/entries/stats?period=month&anchor=2026-10-01");
        Assert.Equal(35.60m, stats.GetProperty("expense").GetDecimal());
        var group = Assert.Single(stats.GetProperty("expenseGroups").EnumerateArray());
        Assert.Equal("弹性", group.GetProperty("category").GetString());
        Assert.Equal(35.60m, group.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task UpdateIconAndRename_PersistsIconOnTheSameCategory()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await InitializeAsync(client);
        var categories = (await client.GetFromJsonAsync<JsonElement[]>("/api/ledger/categories"))!;
        var dining = categories.Single(category => category.GetProperty("name").GetString() == "餐饮");
        var id = dining.GetProperty("id").GetGuid();

        var icon = await client.PutAsJsonAsync($"/api/ledger/categories/{id}", new
        {
            name = "餐饮",
            isActive = true,
            iconKey = "1f381"
        });
        var rename = await client.PutAsJsonAsync($"/api/ledger/categories/{id}", new
        {
            name = "外食",
            isActive = true
        });

        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var saved = (await client.GetFromJsonAsync<JsonElement[]>("/api/ledger/categories"))!
            .Single(category => category.GetProperty("id").GetGuid() == id);
        Assert.Equal("外食", saved.GetProperty("name").GetString());
        Assert.Equal("1f381", saved.GetProperty("iconKey").GetString());
    }

    [Fact]
    public async Task Reorder_MovesChildToRequestedPositionAndRejectsInvalidOrder()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await InitializeAsync(client);
        var categories = (await client.GetFromJsonAsync<List<EntryCategoryDto>>("/api/ledger/categories", JsonOptions))!;
        var dining = categories.Single(category => category.Name == "餐饮");
        var target = categories.Single(category => category.Name == "弹性");
        var targetIds = categories.Where(category => category.ParentId == target.Id)
            .OrderBy(category => category.SortOrder)
            .Select(category => category.Id)
            .ToList();
        targetIds.Insert(1, dining.Id);

        var invalid = await client.PutAsJsonAsync("/api/ledger/categories/order", new
        {
            kind = "expense",
            ids = new[] { dining.Id },
            parentId = target.Id,
            movingId = dining.Id,
            sourceParentId = dining.ParentId
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var unchanged = (await client.GetFromJsonAsync<List<EntryCategoryDto>>("/api/ledger/categories", JsonOptions))!;
        Assert.Equal(dining.ParentId, unchanged.Single(category => category.Id == dining.Id).ParentId);

        var moved = await client.PutAsJsonAsync("/api/ledger/categories/order", new
        {
            kind = "expense",
            ids = targetIds,
            parentId = target.Id,
            movingId = dining.Id,
            sourceParentId = dining.ParentId
        });

        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        var saved = (await client.GetFromJsonAsync<List<EntryCategoryDto>>("/api/ledger/categories", JsonOptions))!;
        Assert.Equal(targetIds, saved.Where(category => category.ParentId == target.Id)
            .OrderBy(category => category.SortOrder)
            .Select(category => category.Id));
    }

    private static Task InitializeAsync(HttpClient client)
    {
        return client.PostAsJsonAsync("/api/ledger/initialize", new
        {
            startDate = "2026-10-01",
            cashBalance = 1000m
        });
    }
}
