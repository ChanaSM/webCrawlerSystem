using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Crawl.Infrastructure.Db;

/// <summary>Maps onto the tables of Schema.sql, which is the only definition of the database.</summary>
public class CrawlDbContext(DbContextOptions<CrawlDbContext> options) : DbContext(options)
{
    public DbSet<JobEntity> Jobs => Set<JobEntity>();
    public DbSet<PageEntity> Pages => Set<PageEntity>();
    public DbSet<EdgeEntity> Edges => Set<EdgeEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<JobEntity>(job =>
        {
            job.ToTable("jobs");
            job.Property(j => j.Id).HasColumnName("id");
            job.Property(j => j.Url).HasColumnName("url");
            job.Property(j => j.StartHost).HasColumnName("start_host");
            job.Property(j => j.MaxDepth).HasColumnName("max_depth");
            job.Property(j => j.MaxPages).HasColumnName("max_pages");
            job.Property(j => j.Status).HasColumnName("status").HasConversion<string>();
            job.Property(j => j.PageCount).HasColumnName("page_count");
            job.Property(j => j.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");
            job.Property(j => j.StartedAt).HasColumnName("started_at");
            job.Property(j => j.CompletedAt).HasColumnName("completed_at");
            job.Property(j => j.FailureReason).HasColumnName("failure_reason");
        });

        modelBuilder.Entity<PageEntity>(page =>
        {
            page.ToTable("pages");
            page.HasOne<JobEntity>().WithMany().HasForeignKey(p => p.JobId);
            page.Property(p => p.Id).HasColumnName("id");
            page.Property(p => p.JobId).HasColumnName("job_id");
            page.Property(p => p.Url).HasColumnName("url");
            page.Property(p => p.Depth).HasColumnName("depth");
            page.Property(p => p.Status).HasColumnName("status").HasConversion<string>();
            page.Property(p => p.TotalLinks).HasColumnName("total_links");
            page.Property(p => p.Ratio).HasColumnName("ratio");
        });

        modelBuilder.Entity<EdgeEntity>(edge =>
        {
            edge.ToTable("edges");
            edge.HasKey(e => new { e.JobId, e.ParentPageId, e.ChildPageId });
            edge.Property(e => e.JobId).HasColumnName("job_id");
            edge.Property(e => e.ParentPageId).HasColumnName("parent_page_id");
            edge.Property(e => e.ChildPageId).HasColumnName("child_page_id");
        });
    }
}

public class DatabaseHealthCheck(CrawlDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Cannot connect to the database");
}
