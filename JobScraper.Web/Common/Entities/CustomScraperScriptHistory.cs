using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JobScraper.Web.Common.Entities;

public class CustomScraperScriptHistory
{
    public long Id { get; set; }
    public long CustomScraperConfigId { get; set; }
    public CustomScraperConfig CustomScraperConfig { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public string ListScraperScript { get; set; } = "";
    public string? DetailsScraperScript { get; set; }
    public string? PaginationScript { get; set; }
    public bool DetailsScrapingEnabled { get; set; }
}

public class CustomScraperScriptHistoryModelBuilder : IEntityTypeConfiguration<CustomScraperScriptHistory>
{
    public void Configure(EntityTypeBuilder<CustomScraperScriptHistory> builder)
    {
        builder.ToTable("CustomScraperScriptHistories");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ListScraperScript).HasMaxLength(10000);
        builder.Property(x => x.DetailsScraperScript).HasMaxLength(10000);
        builder.Property(x => x.PaginationScript).HasMaxLength(10000);
        builder.HasIndex(x => new { x.CustomScraperConfigId, x.CreatedAt, x.Id })
            .IsDescending(false, true, true);
        builder.HasOne(x => x.CustomScraperConfig).WithMany()
            .HasForeignKey(x => x.CustomScraperConfigId).OnDelete(DeleteBehavior.Cascade);
    }
}