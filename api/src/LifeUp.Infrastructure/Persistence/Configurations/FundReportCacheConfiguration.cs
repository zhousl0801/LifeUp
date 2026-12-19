using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LifeUp.Infrastructure.Persistence.Configurations;

// Public market data only. No position IDs, ledger amounts or user details.
internal sealed class CachedFundReport
{
    public required string Code { get; init; }
    public DateOnly Period { get; init; }
    public required string Payload { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
}

internal sealed class FundReportCacheConfiguration : IEntityTypeConfiguration<CachedFundReport>
{
    public void Configure(EntityTypeBuilder<CachedFundReport> builder)
    {
        builder.ToTable("fund_report_cache");
        builder.HasKey(x => new { x.Code, x.Period });
        builder.Property(x => x.Code).HasColumnName("code").HasMaxLength(6);
        builder.Property(x => x.Period).HasColumnName("period");
        builder.Property(x => x.Payload).HasColumnName("payload").HasColumnType("jsonb");
        builder.Property(x => x.CheckedAt).HasColumnName("checked_at");
    }
}
