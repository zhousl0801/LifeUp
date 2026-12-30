using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using LifeUp.Application.Capital;
using LifeUp.Application.Cash;
using LifeUp.Application.History;
using LifeUp.Application.Funds;
using LifeUp.Application.Gold;
using LifeUp.Application.Ingest;
using LifeUp.Api.Plans;
using LifeUp.Api.Quotes;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Mutations;
using LifeUp.Application.Plans;
using LifeUp.Application.Provident;
using LifeUp.Application.Quotes;
using LifeUp.Application.Salary;
using LifeUp.Application.Stocks;
using LifeUp.Infrastructure.Backup;
using LifeUp.Infrastructure.Ingest;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Infrastructure.Quotes;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    });
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.AddOpenApi();
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (allowedOrigins.Contains("*"))
{
    throw new InvalidOperationException("Cors:AllowedOrigins 必须指定具体来源，不能使用通配符。");
}

if (allowedOrigins.Length > 0)
{
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
        policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod()));
}

var connectionString = builder.Configuration.GetConnectionString("Default");

if (string.IsNullOrWhiteSpace(connectionString))
{
    connectionString = "Host=localhost;Port=5432;Database=asset_keeper";
}

connectionString = Program.ApplyDefaultPoolSettings(connectionString);

builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(
    connectionString,
    npgsql => npgsql.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), errorCodesToAdd: null)));
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<BusinessDateProvider>();
builder.Services.AddSingleton<ReplayDataCache>();
builder.Services.AddSingleton<DerivedReadCache>();
builder.Services.AddSingleton<LedgerReplayCalculator>();
builder.Services.AddScoped<ILedgerRepository, LedgerRepository>();
builder.Services.AddScoped<IPlanRepository, PlanRepository>();
builder.Services.AddScoped<MutationExecutor>();
builder.Services.AddScoped<LedgerHistoryRebuilder>();
builder.Services.AddScoped<LedgerService>();
builder.Services.AddScoped<TrendService>();
builder.Services.AddScoped<MonthChangeService>();
builder.Services.AddScoped<CapitalDefaultResolver>();
builder.Services.AddScoped<CapitalProjectionCalculator>();
builder.Services.AddScoped<CapitalGoalService>();
builder.Services.AddScoped<BadgeService>();
builder.Services.AddScoped<LedgerEntryService>();
builder.Services.AddScoped<EntryStatsService>();
builder.Services.AddScoped<CategoryService>();
builder.Services.AddScoped<CashService>();
builder.Services.AddScoped<ProvidentFundService>();
builder.Services.AddScoped<GoldService>();
builder.Services.AddScoped<StockService>();
builder.Services.AddScoped<FundService>();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<FullFundReports>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(9);
    client.MaxResponseContentBufferSize = 16 * 1024 * 1024;
    client.DefaultRequestHeaders.Referrer = new Uri("https://fundf10.eastmoney.com/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("LifeUp/1.0");
});
builder.Services.AddHttpClient<IFundDisclosureProvider, EastmoneyDisclosureProvider>(client => client.Timeout = TimeSpan.FromSeconds(6));
builder.Services.AddHttpClient<IFundAllocationProvider, EastmoneyAllocationProvider>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
    client.DefaultRequestHeaders.Referrer = new Uri("https://fundf10.eastmoney.com/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("LifeUp/1.0");
});
builder.Services.AddScoped<FundGroupService>();
builder.Services.AddScoped<FundReturnService>();
builder.Services.AddScoped<BackupService>();
builder.Services.Configure<QuoteRefreshOptions>(builder.Configuration.GetSection("QuoteRefreshScheduler"));
builder.Services.AddSingleton<QuoteRefreshMonitor>();
builder.Services.AddSingleton<StockCloseConfirmationCache>();
builder.Services.AddScoped<QuoteRefreshService>();
builder.Services.AddHostedService<QuoteRefreshSchedulerService>();
builder.Services.AddHostedService<FundReportRefreshService>();
builder.Services.AddScoped<HistoryService>();
builder.Services.AddScoped<PlanService>();
builder.Services.AddScoped<PlanExecutionService>();
builder.Services.AddScoped<SalaryProfileService>();
builder.Services.Configure<PlanSchedulerOptions>(builder.Configuration.GetSection("PlanScheduler"));
builder.Services.AddHostedService<PlanSchedulerService>();
builder.Services.Configure<QuickEntryOptions>(builder.Configuration.GetSection(QuickEntryOptions.SectionName));
builder.Services.AddSingleton<QuickEntryRateLimiter>();
builder.Services.AddScoped<QuickEntryService>();
builder.Services.AddHttpClient<IQuickEntryModelClient, OpenAiCompatibleQuickEntryModelClient>((services, client) =>
{
    var options = services.GetRequiredService<IOptions<QuickEntryOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 3, 60));
    client.MaxResponseContentBufferSize = 256 * 1024;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("LifeUp/1.0");
});
builder.Services.Configure<QuoteProviderOptions>(builder.Configuration.GetSection("QuoteProviders"));

static void ConfigureQuoteHttpClient(IServiceProvider services, HttpClient client, Func<QuoteProviderOptions, string> selectBaseUrl)
{
    var options = services.GetRequiredService<IOptions<QuoteProviderOptions>>().Value;
    client.BaseAddress = new Uri(selectBaseUrl(options));
    client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("LifeUp/1.0");
}

builder.Services.AddHttpClient<IFundQuoteProvider, EastmoneyFundQuoteProvider>((services, client) =>
    ConfigureQuoteHttpClient(services, client, options => options.FundBaseUrl));
builder.Services.AddHttpClient<SgeGoldQuoteProvider>((services, client) =>
    ConfigureQuoteHttpClient(services, client, options => options.GoldSgeBaseUrl));
builder.Services.AddHttpClient<SgeDelayedGoldQuoteProvider>((services, client) =>
    ConfigureQuoteHttpClient(services, client, options => options.GoldSgeDelayedBaseUrl));
builder.Services.AddHttpClient<IcbcGoldQuoteProvider>((services, client) =>
    ConfigureQuoteHttpClient(services, client, options => options.GoldBaseUrl));
builder.Services.AddScoped<IGoldQuoteProvider, GoldQuoteProvider>();
builder.Services.AddHttpClient<TencentStockQuoteProvider>((services, client) =>
    ConfigureQuoteHttpClient(services, client, options => options.StockTencentBaseUrl));
builder.Services.AddHttpClient<SinaStockQuoteProvider>((services, client) =>
    ConfigureQuoteHttpClient(services, client, options => options.StockSinaBaseUrl));
builder.Services.AddScoped<IStockQuoteProvider, StockQuoteProvider>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseResponseCompression();

if (app.Environment.IsProduction())
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    // 生产使用 PostgreSQL；内存数据库（集成测试）没有迁移。
    if (db.Database.IsRelational())
    {
        await db.Database.MigrateAsync();
    }
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
if (allowedOrigins.Length > 0)
{
    app.UseCors();
}

app.UseDefaultFiles();
var contentTypeProvider = new FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".shortcut"] = "application/octet-stream";

var staticFileOptions = new StaticFileOptions
{
    ContentTypeProvider = contentTypeProvider,
    OnPrepareResponse = context =>
    {
        var fileName = context.File.Name;
        var path = context.Context.Request.Path;

        if (path.StartsWithSegments("/shortcuts"))
        {
            context.Context.Response.Headers.CacheControl = "no-cache";
            context.Context.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
            context.Context.Response.Headers.XContentTypeOptions = "nosniff";
            return;
        }

        context.Context.Response.Headers.CacheControl = fileName switch
        {
            "index.html" or "sw.js" or "registerSW.js" or "manifest.webmanifest" => "no-cache",
            _ when path.StartsWithSegments("/assets") => "public, max-age=31536000, immutable",
            _ => "public, max-age=86400"
        };
    }
};
app.UseStaticFiles(staticFileOptions);

app.MapControllers();
app.MapFallbackToFile("index.html", staticFileOptions);

app.Run();

public partial class Program
{
    private const int DefaultMaxPoolSize = 5;
    private const int DefaultConnectionIdleLifetimeSeconds = 30;
    private const int DefaultConnectionPruningIntervalSeconds = 10;

    private const string MaxPoolSizeKey = "Maximum Pool Size";
    private const string ConnectionIdleLifetimeKey = "Connection Idle Lifetime";
    private const string ConnectionPruningIntervalKey = "Connection Pruning Interval";

    /// <summary>
    /// 为未显式配置连接池参数的 Npgsql 连接串补充保守默认值，避免受限连接池环境占满会话。
    /// </summary>
    internal static string ApplyDefaultPoolSettings(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var connectionBuilder = new NpgsqlConnectionStringBuilder(connectionString);

        if (!connectionBuilder.Pooling)
        {
            return connectionString;
        }

        // Npgsql 的 ContainsKey 对所有已知关键字都返回 true；
        // 解析时同义别名会归一化到规范键名，用 ShouldSerialize 才能准确判断是否显式配置。
        var hasChanges = false;

        if (!connectionBuilder.ShouldSerialize(MaxPoolSizeKey))
        {
            connectionBuilder.MaxPoolSize = Math.Max(DefaultMaxPoolSize, connectionBuilder.MinPoolSize);
            hasChanges = true;
        }

        if (!connectionBuilder.ShouldSerialize(ConnectionIdleLifetimeKey))
        {
            connectionBuilder.ConnectionIdleLifetime = Math.Max(
                DefaultConnectionIdleLifetimeSeconds,
                connectionBuilder.ConnectionPruningInterval);
            hasChanges = true;
        }

        if (!connectionBuilder.ShouldSerialize(ConnectionPruningIntervalKey))
        {
            connectionBuilder.ConnectionPruningInterval = connectionBuilder.ConnectionIdleLifetime > 0
                ? Math.Min(DefaultConnectionPruningIntervalSeconds, connectionBuilder.ConnectionIdleLifetime)
                : DefaultConnectionPruningIntervalSeconds;
            hasChanges = true;
        }

        return hasChanges ? connectionBuilder.ConnectionString : connectionString;
    }
}
